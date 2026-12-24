using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace XRNet
{
    /// <summary>
    /// Güncelleme: arka planda eski bir XR Net çalışırken yenisi açılırsa eskisini kapatıp yerine geçer.
    /// Bu olmadan yeni exe sadece eski sürümün penceresini öne getiriyordu ve güncelleme hiç görünmüyordu.
    /// </summary>
    internal static class Takeover
    {
        private const int QueryEndSession = 0x11, EndSession = 0x16;
        private const int CloseWaitMs = 8000;
        private const int QueryLimitedInformation = 0x1000;

        private delegate bool EnumProc(IntPtr window, IntPtr arg);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr arg);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, int msg, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);

        /// <summary>Çalışan daha eski kopyalar (kendisi ve okunamayanlar hariç).</summary>
        public static List<Process> OlderCopies()
        {
            var mine = Assembly.GetExecutingAssembly().GetName().Version;
            var found = new List<Process>();
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
            {
                if (p.Id != me && p.ProcessName.StartsWith("XRNet", StringComparison.OrdinalIgnoreCase) && IsOlder(PathOf(p), mine)) found.Add(p);
                else p.Dispose();
            }
            return found;
        }

        /// <summary>Dosya bu sürümden eski bir XR Net mi. 1.3.0 ve öncesinde sürüm bilgisi 0.0.0.0 idi.</summary>
        internal static bool IsOlder(string path, Version mine)
        {
            if (path == null) return false;
            try
            {
                var name = AssemblyName.GetAssemblyName(path);
                return name.Name.StartsWith("XRNet", StringComparison.OrdinalIgnoreCase) && name.Version < mine;
            }
            catch (Exception ex) { Log.Info("Sürüm okunamadı: {0} ({1})", path, ex.Message); return false; }
        }

        /// <summary>
        /// Çalışan dosyanın şu anki yolu. MainModule açılıştaki yolu söyler: dosya taşınıp yerine yenisi konduysa yeni sürümü gösterirdi.
        /// </summary>
        private static string PathOf(Process p)
        {
            IntPtr handle = OpenProcess(QueryLimitedInformation, false, p.Id);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
            }
            finally { CloseHandle(handle); }
        }

        /// <summary>Eski kopyayı düzgünce kapatır; cevap vermezse sonlandırır. Kapandıysa true.</summary>
        public static bool Close(Process old)
        {
            try
            {
                // X tuşu eski sürümü tepsiye indirir. Oturum kapanış iletisi ise pencereyi gerçekten kapatır:
                // tepsi simgesi silinir, goodbyedpi durur.
                foreach (var window in MainWindows(old.Id))
                {
                    IntPtr answer;
                    SendMessageTimeout(window, QueryEndSession, IntPtr.Zero, IntPtr.Zero, 2, CloseWaitMs, out answer);
                    SendMessageTimeout(window, EndSession, (IntPtr)1, IntPtr.Zero, 2, CloseWaitMs, out answer);
                }
                if (old.WaitForExit(CloseWaitMs)) return true;
                Log.Info("Eski sürüm kendiliğinden kapanmadı, sonlandırılıyor");
                old.Kill();
                return old.WaitForExit(CloseWaitMs);
            }
            catch (System.ComponentModel.Win32Exception ex) { Log.Info("Eski sürüm kapatılamadı: {0}", ex.Message); return false; }
            catch (InvalidOperationException) { return true; } // zaten kapanmış
        }

        private static List<IntPtr> MainWindows(int processId)
        {
            var found = new List<IntPtr>();
            EnumWindows((window, arg) =>
            {
                int owner;
                GetWindowThreadProcessId(window, out owner);
                if (owner != processId) return true;
                var title = new StringBuilder(64);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString() == AppPaths.AppName) found.Add(window);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>XR Net'in kendi goodbyedpi'ı çalışıyor mu: eski sürüm bağlıysa yenisi de bağlanarak açılsın.</summary>
        public static bool WasConnected()
        {
            foreach (var p in Process.GetProcessesByName("goodbyedpi"))
                using (p)
                {
                    string path = PathOf(p);
                    if (path != null && path.StartsWith(AppPaths.BinDir, StringComparison.OrdinalIgnoreCase)) return true;
                }
            return false;
        }
    }
}
