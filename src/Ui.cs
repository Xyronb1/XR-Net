using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace XRNet
{
    /// <summary>Renkler, ölçek ve çizim yardımcıları.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(14, 15, 26);
        public static readonly Color Side = Color.FromArgb(9, 10, 18);
        public static readonly Color Card = Color.FromArgb(24, 26, 43);
        public static readonly Color CardHi = Color.FromArgb(33, 36, 58);
        public static readonly Color Line = Color.FromArgb(44, 48, 72);
        public static readonly Color Text = Color.FromArgb(240, 242, 250);
        public static readonly Color Muted = Color.FromArgb(138, 143, 168);
        public static readonly Color Cyan = Color.FromArgb(29, 214, 231);
        public static readonly Color Purple = Color.FromArgb(139, 92, 246);
        public static readonly Color Green = Color.FromArgb(46, 229, 157);
        public static readonly Color Red = Color.FromArgb(255, 92, 122);
        public static readonly Color Amber = Color.FromArgb(255, 181, 71);

        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        public static Font F(float size, bool bold = false, string family = "Segoe UI")
        {
            string key = family + size + bold;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
                Fonts[key] = f;
            }
            return f;
        }
        public static Font Icons(float size) { return F(size, false, "Segoe MDL2 Assets"); }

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
    /// Tek ortak animasyon saati (~60 FPS). Animasyonlar zamana göre (dt) ilerler; kare gecikse de hız sabit kalır.
    /// Sadece animasyon varken çalışır; o sürede zamanlayıcı çözünürlüğü 1 ms'ye çekilir (Windows 10 2004+ sadece bu süreci etkiler).
    /// </summary>
    internal static class Animator
    {
        private static readonly List<IAnimated> Items = new List<IAnimated>();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static Timer timer;
        private static double last;
        private static bool hiRes;
        /// <summary>Toplam kare sayısı (FPS ölçümü için).</summary>
        public static int Frames;

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

        public static void Run(IAnimated a)
        {
            if (!Items.Contains(a)) Items.Add(a);
            if (timer == null)
            {
                timer = new Timer { Interval = 15 };
                timer.Tick += (s, e) => Tick();
            }
            if (timer.Enabled) return;
            last = Clock.Elapsed.TotalSeconds;
            if (!hiRes) { try { timeBeginPeriod(1); hiRes = true; } catch { } }
            timer.Start();
        }

        private static void Tick()
        {
            double now = Clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.1, Math.Max(0.001, now - last));
            last = now;
            Frames++;
            Step(dt);
            if (Items.Count == 0)
            {
                timer.Stop();
                if (hiRes) { try { timeEndPeriod(1); } catch { } hiRes = false; }
            }
        }

        private static void Step(float dt)
        {
            foreach (var a in Items.ToArray())
            {
                bool more;
                try { more = !a.IsDisposed && a.Animate(dt); }
                catch (ObjectDisposedException) { more = false; }
                if (!more) Items.Remove(a);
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
                     ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
        }

        protected void StartAnim() { Animator.Run(this); }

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

    /// <summary>Sol menü öğesi: ikon + altında yazı.</summary>
    internal sealed class NavItem : XControl
    {
        public string Glyph;
        private bool selected;
        private float selT;
        public bool Selected { get { return selected; } set { selected = value; StartAnim(); } }

        public NavItem(string glyph, string text) { Glyph = glyph; Text = text; BackColor = Theme.Side; }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            selT = Animator.Toward(selT, selected ? 1 : 0, dt / 0.2f, ref more);
            return more;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            var r = ClientRectangle;
            float s = Animator.Ease(selT), h = Animator.Ease(HoverT);
            if (s > 0.01f || h > 0.01f)
            {
                Color bg = Theme.Mix(Theme.Mix(Theme.Side, Theme.Card, h), Theme.CardHi, s);
                using (var p = Theme.Round(new RectangleF(Theme.S(8), Theme.S(4), r.Width - Theme.S(16), r.Height - Theme.S(8)), Theme.S(10)))
                using (var b = new SolidBrush(bg))
                    g.FillPath(b, p);
            }
            if (s > 0.01f)
            {
                float bh = r.Height * 0.5f * s;
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, Theme.S(4), r.Height), Theme.Cyan, Theme.Purple, 90f))
                using (var p = Theme.Round(new RectangleF(0, (r.Height - bh) / 2, Theme.S(3.5f), Math.Max(1, bh)), Theme.S(2)))
                    g.FillPath(b, p);
            }
            Color c = Theme.Mix(Theme.Mix(Theme.Muted, Theme.Text, h), Theme.Cyan, s);
            Theme.Draw(g, Glyph, Theme.Icons(15), c, new RectangleF(0, Theme.S(8), r.Width, r.Height * 0.55f));
            Theme.Draw(g, Text, Theme.F(8.25f, selected), Theme.Mix(Theme.Muted, Theme.Text, Math.Max(s, h)), new RectangleF(0, r.Height * 0.55f, r.Width, r.Height * 0.35f));
        }
    }

    /// <summary>Başlık çubuğu düğmesi (simge ve isteğe bağlı yazı).</summary>
    internal sealed class GlyphButton : XControl
    {
        public string Glyph;
        public bool Danger;
        private bool active;
        public bool Active { get { return active; } set { active = value; Invalidate(); } }

        public GlyphButton(string glyph, string text) { Glyph = glyph; Text = text ?? ""; }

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
            if (active && Text.Length > 0 && HoverT < 0.99f)
            {
                using (var p = Theme.Round(new RectangleF(Theme.S(4), Theme.S(8), r.Width - Theme.S(8), r.Height - Theme.S(16)), Theme.S(8)))
                using (var b = new SolidBrush(Color.FromArgb(40, Theme.Cyan)))
                    g.FillPath(b, p);
            }
            Color c = active ? Theme.Cyan : Theme.Mix(Theme.Muted, Theme.Text, HoverT);
            if (Text.Length == 0)
            {
                Theme.Draw(g, Glyph, Theme.Icons(9), c, r);
                return;
            }
            float iconW = Theme.S(26);
            var size = g.MeasureString(Text, Theme.F(8.5f, active));
            float total = iconW + size.Width;
            float x = (r.Width - total) / 2;
            Theme.Draw(g, Glyph, Theme.Icons(10.5f), c, new RectangleF(x, 0, iconW, r.Height));
            Theme.Draw(g, Text, Theme.F(8.5f, active), c, new RectangleF(x + iconW - Theme.S(4), 0, size.Width + Theme.S(4), r.Height), StringAlignment.Near);
        }
    }

    internal enum GoMode { Idle, Busy, On, Error }

    /// <summary>Speedtest'teki GO düğmesine benzeyen büyük yuvarlak düğme.</summary>
    internal sealed class GoButton : XControl
    {
        private GoMode mode = GoMode.Idle;
        private Color fromC1 = Theme.Cyan, fromC2 = Theme.Purple;
        private float modeT = 1f;      // renk geçişi 0..1
        private float busyT;           // dönen halka görünürlüğü 0..1
        private float onT;             // "açık" nabız görünürlüğü 0..1
        private float textT = 1f;      // yazı geçişi
        private double time;           // dönüş / nabız saati (sn)
        public string MainText = "AÇ";
        public string SubText = "";
        private string shownMain = "AÇ";

        public GoMode Mode
        {
            get { return mode; }
            set
            {
                if (value == mode) { StartAnim(); return; }
                Color a, b;
                CurrentColors(out a, out b);
                fromC1 = a; fromC2 = b;
                mode = value;
                modeT = 0f;
                StartAnim();
            }
        }

        /// <summary>Ekran görüntüsü için geçişleri atla.</summary>
        public void SkipTransitions()
        {
            modeT = 1f; textT = 1f; shownMain = MainText;
            busyT = mode == GoMode.Busy ? 1f : 0f;
            onT = mode == GoMode.On ? 1f : 0f;
            Invalidate();
        }

        private static void TargetColors(GoMode m, out Color c1, out Color c2)
        {
            switch (m)
            {
                case GoMode.On: c1 = Theme.Green; c2 = Theme.Cyan; break;
                case GoMode.Error: c1 = Theme.Red; c2 = Theme.Amber; break;
                default: c1 = Theme.Cyan; c2 = Theme.Purple; break;
            }
        }

        private void CurrentColors(out Color c1, out Color c2)
        {
            Color t1, t2;
            TargetColors(mode, out t1, out t2);
            float k = Animator.Ease(modeT);
            c1 = Theme.Mix(fromC1, t1, k);
            c2 = Theme.Mix(fromC2, t2, k);
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            modeT = Animator.Toward(modeT, 1f, dt / 0.45f, ref more);
            busyT = Animator.Toward(busyT, mode == GoMode.Busy ? 1f : 0f, dt / 0.3f, ref more);
            onT = Animator.Toward(onT, mode == GoMode.On ? 1f : 0f, dt / 0.6f, ref more);
            if (shownMain != MainText)
            {
                // Eski yazı söner, yenisi belirir
                textT -= dt / 0.12f;
                if (textT <= 0f) { shownMain = MainText; textT = 0f; }
                more = true;
            }
            else textT = Animator.Toward(textT, 1f, dt / 0.15f, ref more);
            // Dönme ve nabız sürekli: sadece görünürken çalışır, gizliyken işlemci harcamaz
            if (busyT > 0f || onT > 0f) { time += dt; more = true; }
            return more && Visible;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) StartAnim();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            if (shownMain != MainText) StartAnim();
            float size = Math.Min(Width, Height);
            float pad = Theme.S(16);
            float press = Animator.Ease(DownT) * Theme.S(4);
            var ring = new RectangleF((Width - size) / 2 + pad + press, (Height - size) / 2 + pad + press, size - (pad + press) * 2, size - (pad + press) * 2);
            float rw = Theme.S(5);
            float hover = Animator.Ease(HoverT);
            float busy = Animator.Ease(busyT);
            float on = Animator.Ease(onT);

            Color c1, c2;
            CurrentColors(out c1, out c2);

            // Yumuşak parıltı; açıkken yavaşça nefes alır
            float breath = 0.5f + 0.5f * (float)Math.Sin(time * Math.PI * 2 / 2.6);
            float glow = (1f - busy) * (1f + 0.6f * hover + on * (0.4f + 1.1f * breath));
            if (glow > 0.02f)
            {
                for (int i = 6; i >= 1; i--)
                {
                    float grow = i * Theme.S(2.2f) + on * breath * Theme.S(1.5f);
                    var gr = RectangleF.Inflate(ring, grow, grow);
                    using (var pen = new Pen(Color.FromArgb(Math.Min(255, (int)(10 * glow)), c1), Theme.S(3)))
                        g.DrawEllipse(pen, gr);
                }
            }

            // İç dolgu
            var inner = RectangleF.Inflate(ring, -rw * 1.6f, -rw * 1.6f);
            using (var b = new SolidBrush(Theme.Mix(Theme.Mix(Theme.Card, Theme.CardHi, hover), Theme.Card, DownT)))
                g.FillEllipse(b, inner);

            // Tam halka (sabit durum)
            if (busy < 0.99f)
            {
                int a = (int)(255 * (1f - busy));
                using (var lb = new LinearGradientBrush(ring, Color.FromArgb(a, c1), Color.FromArgb(a, c2), 45f))
                using (var pen = new Pen(lb, rw))
                    g.DrawEllipse(pen, ring);
            }
            // Dönen halka (bağlanırken): sabit hızda döner, yay uzunluğu nefes alır
            if (busy > 0.01f)
            {
                int a = (int)(255 * busy);
                using (var pen = new Pen(Color.FromArgb(a, Theme.Line), rw)) g.DrawEllipse(pen, ring);
                float spin = (float)(time * 300 % 360);
                float sweep = 70f + 90f * (float)(0.5 + 0.5 * Math.Sin(time * 3.2));
                using (var lb = new LinearGradientBrush(ring, Color.FromArgb(a, c1), Color.FromArgb(a, c2), spin))
                using (var pen = new Pen(lb, rw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawArc(pen, ring, spin, sweep);
                    g.DrawArc(pen, ring, spin + 180, sweep * 0.45f);
                }
            }

            // Yazılar (geçişte söner/belirir)
            float tk = Animator.Ease(textT);
            float mainSize = shownMain.Length > 4 ? 20f : 30f;
            var mainRect = new RectangleF(inner.X, inner.Y + (1f - tk) * Theme.S(6), inner.Width, inner.Height * 0.92f);
            Theme.Draw(g, shownMain, Theme.F(mainSize, true), Color.FromArgb((int)(255 * tk), Theme.Text), mainRect);
            if (!string.IsNullOrEmpty(SubText))
                Theme.Draw(g, SubText, Theme.F(8.5f), Theme.Mix(Theme.Muted, Theme.Green, on),
                    new RectangleF(inner.X, inner.Y + inner.Height * 0.62f, inner.Width, inner.Height * 0.16f));
        }
    }

    /// <summary>Hız göstergesi (0-1000 Mbps, Speedtest benzeri doğrusal olmayan ölçek).</summary>
    internal sealed class Gauge : XControl
    {
        private static readonly double[] Marks = { 0, 5, 10, 50, 100, 250, 500, 750, 1000 };
        private double target;   // ölçülen değer
        private double value;    // ekranda gösterilen (hedefe yumuşakça yaklaşır)
        private float colorT;    // indirme -> yükleme renk geçişi
        public string Caption = "HAZIR";
        public bool UploadColors;

        public Gauge() { Cursor = Cursors.Default; }

        /// <summary>Hedef değer: ibre ve sayı ~60 FPS ile yumuşakça buraya kayar.</summary>
        public double Value { get { return target; } set { target = Math.Max(0, value); StartAnim(); } }

        public void SetInstant(double v) { target = value = Math.Max(0, v); colorT = UploadColors ? 1 : 0; Invalidate(); }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            // Üstel yumuşatma: ölçüm 150 ms'de bir gelse de ibre her karede akar
            double k = 1 - Math.Exp(-dt * 7.5);
            value += (target - value) * k;
            if (Math.Abs(target - value) < Math.Max(0.02, target * 0.001)) value = target; else more = true;
            colorT = Animator.Toward(colorT, UploadColors ? 1f : 0f, dt / 0.35f, ref more);
            return more;
        }

        private static float Frac(double v)
        {
            if (v <= 0) return 0;
            for (int i = 1; i < Marks.Length; i++)
            {
                if (v <= Marks[i])
                    return (float)((i - 1 + (v - Marks[i - 1]) / (Marks[i] - Marks[i - 1])) / (Marks.Length - 1));
            }
            return 1f;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float size = Math.Min(Width, Height * 1.12f);
            float pad = Theme.S(14);
            var r = new RectangleF((Width - size) / 2 + pad, pad, size - pad * 2, size - pad * 2);
            float w = Theme.S(13);
            const float start = 135f, sweep = 270f;

            using (var pen = new Pen(Theme.Card, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, r, start, sweep);

            float f = Frac(value);
            float ct = Animator.Ease(colorT);
            Color c1 = Theme.Mix(Theme.Cyan, Theme.Purple, ct);
            Color c2 = Theme.Mix(Theme.Purple, Color.FromArgb(232, 121, 249), ct);
            if (f > 0.002f)
            {
                using (var lb = new LinearGradientBrush(RectangleF.Inflate(r, w, w), c1, c2, 0f))
                using (var pen = new Pen(lb, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, r, start, sweep * f);
            }

            // Ölçek yazıları
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            float labelR = r.Width / 2 - w - Theme.S(14);
            for (int i = 0; i < Marks.Length; i++)
            {
                double ang = (start + sweep * i / (Marks.Length - 1)) * Math.PI / 180;
                float lx = cx + (float)Math.Cos(ang) * labelR, ly = cy + (float)Math.Sin(ang) * labelR;
                Theme.Draw(g, Marks[i].ToString(), Theme.F(7.5f), Theme.Muted, new RectangleF(lx - Theme.S(20), ly - Theme.S(9), Theme.S(40), Theme.S(18)));
            }

            // İbre
            double na = (start + sweep * f) * Math.PI / 180;
            float nl = labelR - Theme.S(16);
            var tip = new PointF(cx + (float)Math.Cos(na) * nl, cy + (float)Math.Sin(na) * nl);
            var n1 = new PointF(cx + (float)Math.Cos(na + Math.PI / 2) * Theme.S(4), cy + (float)Math.Sin(na + Math.PI / 2) * Theme.S(4));
            var n2 = new PointF(cx + (float)Math.Cos(na - Math.PI / 2) * Theme.S(4), cy + (float)Math.Sin(na - Math.PI / 2) * Theme.S(4));
            using (var lb = new LinearGradientBrush(new PointF(cx, cy), tip, Color.FromArgb(0, Theme.Text), Theme.Text))
                g.FillPolygon(lb, new[] { n1, tip, n2 });

            // Değer
            string vs = value >= 100 ? value.ToString("0") : value.ToString("0.0");
            Theme.Draw(g, vs, Theme.F(22f, true), Theme.Text, new RectangleF(r.X, cy + Theme.S(18), r.Width, Theme.S(40)));
            Theme.Draw(g, "Mbps", Theme.F(8.5f), Theme.Muted, new RectangleF(r.X, cy + Theme.S(56), r.Width, Theme.S(18)));
            Theme.Draw(g, Caption, Theme.F(8f, true), Theme.Mix(Theme.Cyan, c2, ct), new RectangleF(r.X, cy + Theme.S(76), r.Width, Theme.S(18)));
        }
    }

    /// <summary>Yuvarlatılmış düğme: dolu (gradyan) veya çerçeveli.</summary>
    internal sealed class PillButton : XControl
    {
        public bool Primary;

        public PillButton(string text, bool primary) { Text = text; Primary = primary; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            using (var p = Theme.Round(r, r.Height / 2))
            {
                if (!Enabled)
                {
                    using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                    Theme.Draw(g, Text, Theme.F(9f, true), Theme.Muted, r);
                    return;
                }
                float h = Animator.Ease(HoverT);
                if (Primary)
                {
                    Color a = Theme.Mix(Theme.Mix(Theme.Cyan, Color.White, 0.15f * h), Theme.Card, 0.25f * DownT);
                    Color b2 = Theme.Mix(Theme.Mix(Theme.Purple, Color.White, 0.15f * h), Theme.Card, 0.25f * DownT);
                    using (var lb = new LinearGradientBrush(r, a, b2, 0f)) g.FillPath(lb, p);
                    Theme.Draw(g, Text, Theme.F(9f, true), Color.White, r);
                }
                else
                {
                    if (h > 0.01f) using (var b = new SolidBrush(Color.FromArgb((int)(255 * h), Theme.Mix(Theme.CardHi, Theme.Card, DownT)))) g.FillPath(b, p);
                    using (var pen = new Pen(Theme.Mix(Theme.Line, Theme.Muted, h), Theme.S(1.2f))) g.DrawPath(pen, p);
                    Theme.Draw(g, Text, Theme.F(9f, true), Theme.Text, r);
                }
            }
        }
    }

    /// <summary>Başlık + değer gösteren küçük kart.</summary>
    internal sealed class InfoCard : XControl
    {
        public string Title;
        public string Value = "—";
        public Color ValueColor = Theme.Text;
        public string Glyph;

        public InfoCard(string glyph, string title) { Glyph = glyph; Title = title; Cursor = Cursors.Default; }

        public void Set(string value, Color color) { Value = value; ValueColor = color; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var p = Theme.Round(r, Theme.S(12)))
            using (var b = new SolidBrush(Theme.Card))
                g.FillPath(b, p);
            float ix = Theme.S(14);
            Theme.Draw(g, Glyph, Theme.Icons(11), Theme.Cyan, new RectangleF(ix, Theme.S(10), Theme.S(18), Theme.S(18)));
            Theme.Draw(g, Title.ToUpper(new System.Globalization.CultureInfo("tr-TR")), Theme.F(7.5f, true), Theme.Muted, new RectangleF(ix + Theme.S(24), Theme.S(10), Width - ix - Theme.S(30), Theme.S(18)), StringAlignment.Near);
            Theme.Draw(g, Value, Theme.F(10.5f, true), ValueColor, new RectangleF(ix, Theme.S(32), Width - ix * 2, Height - Theme.S(38)), StringAlignment.Near, StringAlignment.Near);
        }
    }

    /// <summary>Hız testi sonuç hücresi.</summary>
    internal sealed class StatCell : XControl
    {
        public string Title, Unit, Value = "—", Extra = "";
        public Color Accent;

        public StatCell(string title, string unit, Color accent) { Title = title; Unit = unit; Accent = accent; Cursor = Cursors.Default; }

        public void Set(string value, string extra) { Value = value; Extra = extra ?? ""; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            Theme.Draw(g, Title, Theme.F(7.5f, true), Accent, new RectangleF(0, 0, Width, Theme.S(16)));
            Theme.Draw(g, Value, Theme.F(14f, true), Theme.Text, new RectangleF(0, Theme.S(15), Width, Theme.S(28)));
            Theme.Draw(g, Extra.Length > 0 ? Extra : Unit, Theme.F(7.5f), Theme.Muted, new RectangleF(0, Theme.S(42), Width, Theme.S(16)));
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
            SetStyle(ControlStyles.Selectable, true);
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
                var row = new RectangleF(0, i * rh - scrollY, rowW, rh - Theme.S(3));
                using (var p = Theme.Round(row, Theme.S(7)))
                using (var b = new SolidBrush(i == hoverRow ? Theme.CardHi : Theme.Card))
                    g.FillPath(b, p);

                Color c; string chip;
                switch (t.Status)
                {
                    case TweakStatus.Applied: c = Theme.Green; chip = "Hazır"; break;
                    case TweakStatus.Missing: c = Theme.Amber; chip = "Eksik"; break;
                    case TweakStatus.Failed: c = Theme.Red; chip = "Hata"; break;
                    case TweakStatus.Unsupported: c = Theme.Muted; chip = "Yok"; break;
                    default: c = Theme.Muted; chip = "…"; break;
                }
                float d = Theme.S(7);
                using (var b = new SolidBrush(c))
                    g.FillEllipse(b, Theme.S(10), row.Y + (row.Height - d) / 2, d, d);
                var titleColor = t.Status == TweakStatus.Unsupported ? Theme.Muted : Theme.Text;
                Theme.Draw(g, t.Title, Theme.F(8.75f), titleColor, new RectangleF(Theme.S(26), row.Y, rowW - Theme.S(100), row.Height), StringAlignment.Near);

                var chipR = new RectangleF(rowW - Theme.S(70), row.Y + Theme.S(4), Theme.S(60), row.Height - Theme.S(8));
                using (var p = Theme.Round(chipR, chipR.Height / 2))
                using (var b = new SolidBrush(Color.FromArgb(38, c)))
                    g.FillPath(b, p);
                Theme.Draw(g, chip, Theme.F(7.5f, true), c, chipR);
            }

            if (CanScroll)
            {
                var th = ThumbRect();
                var track = new RectangleF(th.X, 0, th.Width, Height);
                using (var p = Theme.Round(track, th.Width / 2))
                using (var b = new SolidBrush(Theme.Card))
                    g.FillPath(b, p);
                using (var p = Theme.Round(th, th.Width / 2))
                using (var b = new SolidBrush(dragging ? Theme.Cyan : Theme.Muted))
                    g.FillPath(b, p);
            }
        }
    }

    /// <summary>Açma/kapama anahtarı + yazı.</summary>
    internal sealed class Toggle : XControl
    {
        private bool on;
        private float onT;
        public event EventHandler CheckedChanged;
        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                if (IsHandleCreated && Visible) StartAnim(); else { onT = on ? 1 : 0; Invalidate(); }
                var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty);
            }
        }

        public Toggle(string text) { Text = text; }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            onT = Animator.Toward(onT, on ? 1f : 0f, dt / 0.18f, ref more);
            return more;
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float h = Theme.S(18), w = Theme.S(34);
            var track = new RectangleF(1, (Height - h) / 2, w, h);
            float t = Animator.Ease(onT);
            using (var p = Theme.Round(track, h / 2))
            {
                using (var b = new SolidBrush(Theme.Line)) g.FillPath(b, p);
                if (t > 0.01f)
                    using (var lb = new LinearGradientBrush(track, Color.FromArgb((int)(255 * t), Theme.Cyan), Color.FromArgb((int)(255 * t), Theme.Purple), 0f))
                        g.FillPath(lb, p);
            }
            float k = h - Theme.S(5);
            float x0 = track.X + Theme.S(2.5f), x1 = track.Right - k - Theme.S(2.5f);
            using (var b = new SolidBrush(Color.White))
                g.FillEllipse(b, x0 + (x1 - x0) * t, track.Y + Theme.S(2.5f), k, k);
            Theme.Draw(g, Text, Theme.F(8.75f), Theme.Mix(Theme.Muted, Theme.Text, HoverT), new RectangleF(w + Theme.S(10), 0, Width - w - Theme.S(10), Height), StringAlignment.Near);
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

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
            using (var b = new SolidBrush(sel ? Theme.CardHi : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            Color fg = !Enabled ? Theme.Muted : sel ? Theme.Cyan : Theme.Text;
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
            e.TextColor = !e.Item.Enabled ? Theme.Muted : e.Item.Selected ? Theme.Cyan : Theme.Text;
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

            var titleLbl = new Label { Text = title, Font = Theme.F(12f, true), ForeColor = Theme.Text, AutoSize = false,
                Location = new Point(Theme.S(24), Theme.S(18)), Size = new Size(w - Theme.S(48), Theme.S(28)) };
            var bodyLbl = new Label { Text = body, Font = Theme.F(9.25f), ForeColor = Theme.Muted, AutoSize = false,
                Location = new Point(Theme.S(24), Theme.S(52)), Size = new Size(w - Theme.S(48), bodySize.Height + Theme.S(4)) };
            var ok = new PillButton(okText, true) { BackColor = Theme.Card, Size = new Size(Theme.S(130), Theme.S(36)) };
            ok.Location = new Point(w - Theme.S(24) - ok.Width, ClientSize.Height - Theme.S(54));
            ok.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(titleLbl); Controls.Add(bodyLbl); Controls.Add(ok);
            if (cancelText != null)
            {
                var cancel = new PillButton(cancelText, false) { BackColor = Theme.Card, Size = new Size(Theme.S(100), Theme.S(36)) };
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
            using (var b = new LinearGradientBrush(new Rectangle(0, 0, Width, Theme.S(3)), Theme.Cyan, Theme.Purple, 0f))
                e.Graphics.FillRectangle(b, 0, 0, Width, Theme.S(3));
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
