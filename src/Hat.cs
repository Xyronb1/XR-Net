using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace XRNet
{
    /// <summary>
    /// Pencere açıkken saniyede bir gerçek ping. Son bir dakikanın gecikmesini ve kaybını tutar.
    /// UI thread'inde kullanılır; ölçüm arka planda sürer.
    /// </summary>
    internal sealed class LinePing : IDisposable
    {
        public const int Keep = 60;
        private const int TimeoutMs = 1000;
        private static readonly string[] Targets = { "1.1.1.1", "8.8.8.8" };
        private readonly Timer timer = new Timer { Interval = 1000 };
        private readonly List<float> samples = new List<float>();
        private readonly Func<bool> wanted;
        private bool busy;
        private int misses;

        /// <summary>Yeni ölçüm geldi; parametre: cevap gelmedi mi.</summary>
        public event Action<bool> Sampled;
        /// <summary>Gecikmeler (ms); NaN: cevap gelmedi.</summary>
        public IList<float> Samples { get { return samples; } }

        public LinePing(Func<bool> wanted)
        {
            this.wanted = wanted;
            timer.Tick += (s, e) => Measure();
        }

        public void Start() { timer.Start(); }

        /// <summary>Ortanca gecikme (ms); ölçüm yoksa null.</summary>
        public int? Ms
        {
            get
            {
                var got = samples.Where(v => !float.IsNaN(v)).OrderBy(v => v).ToList();
                return got.Count == 0 ? (int?)null : (int)Math.Round(got[got.Count / 2]);
            }
        }

        /// <summary>Kayıp yüzdesi; birkaç ölçüm birikmeden null.</summary>
        public double? Loss { get { return samples.Count < 5 ? (double?)null : 100.0 * samples.Count(float.IsNaN) / samples.Count; } }

        private async void Measure()
        {
            if (!wanted()) { samples.Clear(); return; }
            if (busy) return;
            busy = true;
            float ms = float.NaN;
            try
            {
                using (var ping = new Ping())
                {
                    var r = await ping.SendPingAsync(Targets[misses / 3 % Targets.Length], TimeoutMs);
                    if (r.Status == IPStatus.Success) ms = Math.Max(1, r.RoundtripTime);
                }
            }
            catch (PingException) { } // hat yok: gönderilemeyen paket de kayıptır
            catch (ObjectDisposedException) { return; }
            finally { busy = false; }
            // Hiç cevap gelmediyse bu kayıp değil: bazı ağlar ping'i toptan kapatır
            if (float.IsNaN(ms) && samples.Count == 0) { misses++; return; }
            Add(ms);
        }

        public void Add(float ms)
        {
            samples.Add(ms);
            if (samples.Count > Keep) samples.RemoveAt(0);
            var h = Sampled;
            if (h != null) h(float.IsNaN(ms));
        }

        public void Dispose() { timer.Dispose(); }
    }

    internal enum GoMode { Idle, Busy, On, Error }

    /// <summary>
    /// Pencereyi boydan boya geçen hat ve ortasındaki şalter. Kol gerçek bir yayla kapanır, kontağa değince seker; değdiği
    /// an akım iki yana yürür. Hattan geçen her nokta gerçek bir pingdir: gider, cevabı döner; cevap gelmezse yolda söner.
    /// </summary>
    internal sealed class HatPanel : XControl
    {
        private sealed class Dot { public float At; public bool Lost; }

        private const float Open = 0.56f; // radyan
        private readonly List<Dot> dots = new List<Dot>();
        private GoMode mode = GoMode.Idle;
        private bool cut, touched;
        private float angle = Open, speed, current, clock;

        public HatPanel() { AccessibleRole = AccessibleRole.PushButton; AccessibleName = "Erişimi aç ya da kapat"; TabStop = false; }

        /// <summary>XR Net açık ama internet kesik.</summary>
        public bool Cut { get { return cut; } set { if (cut == value) return; cut = value; StartAnim(); } }

        public GoMode Mode
        {
            get { return mode; }
            set
            {
                if (value == mode) return;
                mode = value; clock = 0; touched = false;
                if (!Animator.Enabled) SkipTransitions(); else StartAnim();
            }
        }

        public void SkipTransitions()
        {
            speed = 0; touched = mode == GoMode.On; current = touched ? 1 : 0;
            angle = touched ? 0 : mode == GoMode.Busy ? 0.3f : Open;
            Invalidate();
        }

        public void Send(bool lost)
        {
            if (mode != GoMode.On || cut || current < 1f || !Visible || !Animator.Enabled) return;
            dots.Add(new Dot { Lost = lost });
            StartAnim();
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            if (!Animator.Enabled) { SkipTransitions(); return false; }
            clock += dt;
            float goal = Open, stiff = 190, damp = 15;
            if (mode == GoMode.On) { goal = -0.05f; stiff = 430; damp = 9; }
            else if (mode == GoMode.Busy) { goal = clock % 1.15f < 0.5f ? 0.13f : 0.42f; stiff = 120; damp = 13; }
            for (float left = Math.Min(dt, 0.05f); left > 0; left -= 0.004f)
            {
                float h = Math.Min(left, 0.004f);
                speed += (-stiff * (angle - goal) - damp * speed) * h;
                angle += speed * h;
                if (angle >= 0) continue;
                angle = 0;
                if (mode == GoMode.On) touched = true;
                speed = Math.Abs(speed) > 0.5f ? -speed * 0.34f : 0;
            }
            bool live = mode == GoMode.On && touched;
            current = live ? Math.Min(1f, current + dt / 0.75f) : Math.Max(0f, current - dt / 0.3f);
            foreach (var d in dots) d.At += dt / 0.62f;
            dots.RemoveAll(d => d.At >= (d.Lost ? 1f : 2f));
            more |= mode == GoMode.Busy || Math.Abs(speed) > 0.01f || Math.Abs(angle - Math.Max(0f, goal)) > 0.004f
                || (live ? current < 1f : current > 0f) || dots.Count > 0;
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
            float y = Height * 0.72f, gap = Math.Min(Theme.S(196), Width * 0.3f), w = 4.5f * Theme.Scale, r = 9f * Theme.Scale;
            float a = Width / 2f - gap / 2, b = Width / 2f + gap / 2, k = 1 - (float)Math.Pow(1 - current, 3);
            bool on = current > 0;
            Color off = mode == GoMode.Error || cut ? Theme.Red : Theme.Faint, arm = on ? Theme.Amp : Theme.Mix(Theme.Text, Color.White, HoverT);
            Segment(g, -w, a, y, w, Theme.Faint, false);
            Segment(g, b, Width + w, y, w, off, cut);
            if (on)
            {
                Segment(g, a - (a + w) * k, a, y, w, Theme.Amp, false);
                if (!cut) Segment(g, b, b + (Width + w - b) * k, y, w, Theme.Amp, false);
            }
            using (var pen = new Pen(arm, w + 2.5f * Theme.Scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, a, y, a + (float)Math.Cos(angle) * gap, y - (float)Math.Sin(angle) * gap);
            Post(g, a, y, r, w, arm);
            Post(g, b, y, r, w, on && !cut ? Theme.Amp : off);
            foreach (var d in dots)
            {
                bool back = d.At > 1;
                float q = back ? 2 - d.At : d.At, x = -w * 2 + (Width + w * 4) * Animator.Ease(q), dr = 5f * Theme.Scale;
                float alpha = d.Lost ? Math.Max(0, 1 - d.At) : back ? 0.55f : 1f;
                using (var brush = new SolidBrush(Color.FromArgb((int)(255 * alpha), d.Lost && d.At > 0.45f ? Theme.Red : Theme.Text)))
                    g.FillEllipse(brush, x - dr, y - dr, dr * 2, dr * 2);
            }
        }

        private static void Segment(Graphics g, float x0, float x1, float y, float w, Color c, bool dashed)
        {
            if (x1 <= x0) return;
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (dashed) { pen.DashCap = DashCap.Round; pen.DashPattern = new[] { 0.4f, 3f }; }
                g.DrawLine(pen, x0, y, x1, y);
            }
        }

        private static void Post(Graphics g, float x, float y, float r, float w, Color c)
        {
            using (var fill = new SolidBrush(Theme.Bg)) g.FillEllipse(fill, x - r, y - r, r * 2, r * 2);
            using (var pen = new Pen(c, w)) g.DrawEllipse(pen, x - r, y - r, r * 2, r * 2);
        }

        /// <summary>Aynı şalterin küçüğü; açma kapama anahtarlarında kullanılır. on: 0 açık kol, 1 kapalı devre (1'i biraz aşabilir).</summary>
        public static void DrawSmall(Graphics g, RectangleF box, float on)
        {
            float y = box.Y + box.Height * 0.66f, w = 2.5f * Theme.Scale, r = 3.6f * Theme.Scale, a = box.X + box.Width * 0.2f, b = box.X + box.Width * 0.8f;
            Color post = Theme.Mix(Theme.Faint, Theme.Amp, on), arm = Theme.Mix(Theme.Muted, Theme.Amp, on);
            double rad = Math.PI / 6 * Math.Max(0, 1 - on);
            using (var pen = new Pen(post, w)) { g.DrawLine(pen, box.X, y, a, y); g.DrawLine(pen, b, y, box.Right, y); }
            using (var pen = new Pen(arm, w + 0.6f * Theme.Scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, a, y, a + (float)Math.Cos(rad) * (b - a), y - (float)Math.Sin(rad) * (b - a));
            using (var fill = new SolidBrush(post)) { g.FillEllipse(fill, a - r, y - r, r * 2, r * 2); g.FillEllipse(fill, b - r, y - r, r * 2, r * 2); }
        }
    }

    /// <summary>Son bir dakikanın pingleri: iki sayı ve her paket için bir çubuk; kırmızı çizgi kaybolan paket.</summary>
    internal sealed class LineStrip : XControl
    {
        private readonly LinePing line;
        private float slide, top = 40;

        public LineStrip(LinePing line)
        {
            this.line = line;
            Cursor = Cursors.Default;
            AccessibleRole = AccessibleRole.Graphic;
            MakePassive();
            line.Sampled += lost =>
            {
                if (Animator.Enabled) slide = 1;
                AccessibleName = "Gecikme " + Latency + " ms, kayıp yüzde " + Lost;
                StartAnim();
            };
        }

        private string Latency { get { var v = line.Ms; return v == null ? "–" : v.ToString(); } }
        private string Lost { get { var v = line.Loss; return v == null ? "–" : v.Value.ToString("0.#"); } }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            float goal = Math.Max(36f, line.Samples.Where(v => !float.IsNaN(v)).DefaultIfEmpty(0f).Max()) * 1.1f;
            slide = Animator.Toward(slide, 0, dt / 0.35f, ref more);
            top += (goal - top) * (Animator.Enabled ? (float)(1 - Math.Exp(-dt * 8)) : 1f);
            return (more || Math.Abs(goal - top) > 1) && Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float x = Figure(g, 0, Latency, "ms", "gecikme", Theme.Text);
            Figure(g, x + Theme.S(34), line.Loss == null ? "–" : "%" + Lost, "", "kayıp", line.Loss > 0 ? Theme.Red : Theme.Text);

            float head = Theme.S(66), h = Height - head - 1, slot = Width / (float)LinePing.Keep, w = Math.Min(Theme.S(5), slot * 0.5f), floor = head + h;
            using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, 0, floor, Width, 1);
            if (line.Samples.Count == 0)
            {
                Theme.Draw(g, "Ölçülüyor. Ağın ping'i kapatıyorsa boş kalır.", Theme.F(9f), Theme.Muted, new RectangleF(0, head, Width, h), StringAlignment.Near);
                return;
            }
            for (int i = 0; i < line.Samples.Count; i++)
            {
                float ms = line.Samples[i], left = Width - (line.Samples.Count - i) * slot + slide * slot + (slot - w) / 2;
                if (float.IsNaN(ms)) { using (var b = new SolidBrush(Theme.Red)) g.FillRectangle(b, left + w / 2 - 1, head, 2, h); continue; }
                float bar = Math.Max(Theme.S(3), (h - Theme.S(2)) * Math.Min(1f, ms / top));
                using (var b = new SolidBrush(i == line.Samples.Count - 1 ? Theme.Amp : Theme.Muted))
                using (var p = Theme.Round(new RectangleF(left, floor - bar, w, bar), w / 2))
                    g.FillPath(b, p);
            }
        }

        /// <summary>Büyük sayı, birimi ve altında adı; bittiği x'i döndürür.</summary>
        private static float Figure(Graphics g, float x, string value, string unit, string label, Color c)
        {
            var big = Theme.N(25f);
            float w = g.MeasureString(value, big, PointF.Empty, StringFormat.GenericTypographic).Width;
            Theme.Draw(g, value, big, c, new RectangleF(x - Theme.S(6), -Theme.S(2), w + Theme.S(20), Theme.S(40)), StringAlignment.Near);
            if (unit.Length > 0) Theme.Draw(g, unit, Theme.F(11f), Theme.Muted, new RectangleF(x + w + Theme.S(3), Theme.S(5), Theme.S(40), Theme.S(32)), StringAlignment.Near);
            Theme.Draw(g, label, Theme.F(9.5f), Theme.Muted, new RectangleF(x - Theme.S(2), Theme.S(36), Theme.S(100), Theme.S(20)), StringAlignment.Near);
            return x + Math.Max(w + Theme.S(unit.Length > 0 ? 30 : 0), Theme.S(58));
        }
    }
}
