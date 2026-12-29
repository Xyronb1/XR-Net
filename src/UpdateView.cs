using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace XRNet
{
    /// <summary>Kullanıcı isteyince tarayıcıda açılan sayfalar.</summary>
    internal static class Web
    {
        public const string Home = "https://github.com/Xyronb1/XR-Net";

        /// <summary>Program yönetici yetkisiyle çalışır; tarayıcı o yetkiyi almasın diye adres Gezgin üzerinden açılır.</summary>
        public static void Open(string url)
        {
            try { using (System.Diagnostics.Process.Start("explorer.exe", "\"" + url + "\"")) { } }
            catch (Exception ex) { Log.Info("Sayfa açılamadı: {0}", ex.Message); }
        }
    }

    /// <summary>
    /// Güncelleme ekranı: sayfaların üstünü kaplar. Hat burada ilerleme çubuğudur, indikçe beyaz soldan sağa yürür.
    /// </summary>
    internal sealed class UpdateView : XControl
    {
        private readonly SwapText title, sub;
        private readonly FlatButton go, later, page;
        private UpdateInfo info;
        private UpdateStep step;
        private bool forced;
        private float shown, target; // hattın beyaz oranı: yumuşatılmış ve gerçek

        public event Action InstallClicked, LaterClicked;

        public UpdateView(Size size)
        {
            Size = size; Visible = false; TabStop = false;
            Cursor = Cursors.Default;
            int x = Theme.S(28), w = size.Width - x * 2;
            title = new SwapText(Theme.N(37f), Theme.Text, StringAlignment.Center) { Bounds = new Rectangle(x - Theme.S(9), Theme.S(8), w, Theme.S(60)) };
            sub = new SwapText(Theme.F(11f), Theme.Muted, StringAlignment.Near) { Bounds = new Rectangle(x - Theme.S(2), title.Bottom, w, Theme.S(24)) };
            go = new FlatButton("Güncelle", true) { TextSize = 14f, Bounds = new Rectangle((size.Width - Theme.S(320)) / 2, Theme.S(250), Theme.S(320), Theme.S(56)) };
            later = new FlatButton("Daha sonra", false) { TextSize = 11f, Bounds = new Rectangle(go.Left, go.Bottom + Theme.S(10), go.Width, Theme.S(42)) };
            page = new FlatButton("GitHub'da gör", false) { TextSize = 10f, Bounds = new Rectangle(size.Width - x - Theme.S(136), later.Bottom + Theme.S(20), Theme.S(136), Theme.S(36)) };
            page.Click += (s, e) => { if (info != null) Web.Open(info.Page); };
            go.Click += (s, e) => { if (go.Enabled && InstallClicked != null) InstallClicked(); };
            later.Click += (s, e) => { if (LaterClicked != null) LaterClicked(); };
            Controls.Add(title); Controls.Add(sub); Controls.Add(go); Controls.Add(later); Controls.Add(page);
        }

        /// <param name="left">Bundan sonra ertelenebilecek güncelleme sayısı; forced ise erteleme yok, program kilitli.</param>
        public void Update(UpdateInfo info, UpdateStep step, double progress, string error, bool forced, int left)
        {
            this.info = info; this.step = step; this.forced = forced;
            if (info == null) return;
            bool busy = step == UpdateStep.Downloading || step == UpdateStep.Installing;
            switch (step)
            {
                case UpdateStep.Downloading:
                    title.Set("İndiriliyor", Theme.Text);
                    sub.Set("%" + (int)(progress * 100) + (forced ? ", bitince kendiliğinden kurulacak" : ", bitince kendiliğinden kurulacak. Bu sırada kullanmaya devam edebilirsin"), Theme.Muted);
                    break;
                case UpdateStep.Installing:
                    title.Set("Kuruluyor", Theme.Text);
                    sub.Set("Pencere bir an kapanıp yeni sürümle açılacak", Theme.Muted);
                    break;
                case UpdateStep.Failed:
                    title.Set("Güncellenemedi", Theme.Red);
                    sub.Set(error ?? "Tekrar dene", Theme.Muted);
                    break;
                default:
                    title.Set("Yeni sürüm " + info.Name, Theme.Text);
                    sub.Set(forced ? "Üç güncellemeyi erteledin, bu zorunlu. Güncellemeden XR Net çalışmaz"
                        : "Sende " + AppPaths.Version + " var. Erteleyebilirsin; " + (left > 0 ? "bundan sonra " + left + " güncelleme daha ertelenebilir" : "bir sonraki güncelleme zorunlu olacak"), Theme.Muted);
                    break;
            }
            target = step == UpdateStep.Downloading ? (float)progress : step == UpdateStep.Installing ? 1f : 0f;
            go.Text = busy ? (step == UpdateStep.Installing ? "Kuruluyor" : "İniyor") : step == UpdateStep.Failed ? "Tekrar dene" : "Güncelle";
            go.Enabled = !busy;
            later.Text = forced ? "Çıkış" : busy ? "Geri dön" : "Daha sonra";
            later.Visible = step != UpdateStep.Installing;
            StartAnim();
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            shown += (target - shown) * (Animator.Enabled ? (float)(1 - Math.Exp(-dt * 7)) : 1f);
            if (Math.Abs(target - shown) < 0.002f) shown = target; else more = true;
            return more && Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float y = Theme.S(190), w = 4.5f * Theme.Scale;
            using (var pen = new Pen(Theme.Idle, w)) g.DrawLine(pen, 0, y, Width, y);
            if (shown > 0) using (var pen = new Pen(Theme.Text, w) { EndCap = LineCap.Round }) g.DrawLine(pen, 0, y, Width * shown, y);
            if (info == null) return;
            float ny = later.Bottom + Theme.S(26);
            Theme.Draw(g, "Bu sürümde", Theme.F(10f, true), Theme.Text, new RectangleF(Theme.S(28) - Theme.S(2), ny, Width, Theme.S(24)), StringAlignment.Near);
            ny += Theme.S(28);
            foreach (string note in info.Notes.Take(6))
            {
                Theme.Draw(g, note, Theme.F(9.75f), Theme.Muted, new RectangleF(Theme.S(26), ny, Width - Theme.S(52), Theme.S(23)), StringAlignment.Near);
                ny += Theme.S(23);
            }
        }
    }
}
