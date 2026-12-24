using System;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace XRNet
{
    /// <summary>
    /// "Başlangıca sabitle": uygulamayı Program Files'a kopyalar ve oturum açılışında en yüksek
    /// yetkiyle (UAC sormadan) çalışan bir Görev Zamanlayıcı görevi oluşturur.
    /// </summary>
    internal static class Startup
    {
        public const string TaskName = "XR Net";

        public static bool IsPinned()
        {
            return Proc.Run(Proc.System32("schtasks.exe"), "/Query /TN \"" + TaskName + "\"", 10000) == 0;
        }

        public static string Pin()
        {
            string current = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string target = AppPaths.InstalledExe;
            Directory.CreateDirectory(AppPaths.InstallDir);
            if (!string.Equals(Path.GetFullPath(current), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(current, target, true); }
                catch (IOException)
                {
                    // Kurulu kopya şu an çalışıyorsa üstüne yazılamaz; o kopya kullanılmaya devam eder.
                    if (!File.Exists(target)) throw;
                    Log.Info("Kurulu kopya kullanımda, güncellenmedi: {0}", target);
                }
            }

            string user = WindowsIdentity.GetCurrent().Name;
            string xml = BuildTaskXml(target, user);
            // Kullanıcının %TEMP%'i yerine sadece yöneticinin yazabildiği klasör: dosya araya girip değiştirilemez.
            string tmp = Path.Combine(AppPaths.InstallDir, "task-" + Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            try
            {
                string output;
                int code = Proc.Run(Proc.System32("schtasks.exe"),
                    "/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", 20000, out output);
                if (code != 0) throw new InvalidOperationException("Görev oluşturulamadı: " + output);
            }
            finally { try { File.Delete(tmp); } catch { } }
            Settings.Store.SetBool("pinned", true);
            Settings.Store.SetBool("autoPinDone", true);
            Log.Info("Başlangıca sabitlendi: {0}", target);
            return target;
        }

        /// <summary>
        /// Sabitliyken başka bir (daha yeni) kopya çalıştırıldıysa Program Files'taki kopyayı onunla değiştirir,
        /// böylece başlangıçta hep son sürüm açılır. Tek örnek kilidi sayesinde kurulu kopya şu an çalışmıyordur.
        /// </summary>
        public static void RefreshInstalledCopy()
        {
            string current = Path.GetFullPath(System.Reflection.Assembly.GetExecutingAssembly().Location);
            string target = AppPaths.InstalledExe;
            if (string.Equals(current, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (File.Exists(target))
                {
                    // Eski bir exe açıldıysa kurulu yeni sürümün üstüne yazma
                    var mine = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                    if (System.Reflection.AssemblyName.GetAssemblyName(target).Version > mine) return;
                    var a = new FileInfo(current); var b = new FileInfo(target);
                    if (a.Length == b.Length && SameBytes(current, target)) return;
                }
                Directory.CreateDirectory(AppPaths.InstallDir);
                File.Copy(current, target, true);
                Log.Info("Kurulu kopya güncellendi: {0}", target);
            }
            catch (Exception ex) { Log.Info("Kurulu kopya güncellenemedi: {0}", ex.Message); }
        }

        private static bool SameBytes(string a, string b)
        {
            byte[] x = File.ReadAllBytes(a), y = File.ReadAllBytes(b);
            if (x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }

        public static void Unpin()
        {
            string output;
            int code = Proc.Run(Proc.System32("schtasks.exe"), "/Delete /TN \"" + TaskName + "\" /F", 15000, out output);
            if (code != 0 && IsPinned()) throw new InvalidOperationException("Görev silinemedi: " + output);
            Settings.Store.SetBool("pinned", false);
            Settings.Store.SetBool("autoPinDone", true);
            Log.Info("Başlangıç sabitlemesi kaldırıldı");
        }

        /// <summary>
        /// Görev ayarları: pil modunda da çalışır, 72 saat sınırı yok, normal öncelik
        /// (varsayılan 7 = düşük öncelik goodbyedpi'ye de geçerdi), açılıştan 10 sn sonra başlar.
        /// </summary>
        private static string BuildTaskXml(string exe, string user)
        {
            string e = SecurityElement.Escape(exe);
            string u = SecurityElement.Escape(user);
            return
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>XR Net: DPI engelini otomatik aşar, tepside sessiz çalışır.</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + u + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + u + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + e + "</Command><Arguments>--tray</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
        }
    }
}
