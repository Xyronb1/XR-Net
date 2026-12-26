using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

// Güncelleme sırasında hangi kopyanın yeni olduğu buradan anlaşılır (Takeover)
[assembly: AssemblyTitle("XR Net")]
[assembly: AssemblyProduct("XR Net")]
[assembly: AssemblyCompany("Xyron")]
[assembly: AssemblyVersion(XRNet.AppPaths.Version)]
[assembly: AssemblyFileVersion(XRNet.AppPaths.Version)]

namespace XRNet
{
    /// <summary>Uygulamanın kullandığı sabit yollar.</summary>
    internal static class AppPaths
    {
        public const string AppName = "XR Net";
        public const string ExeName = "XRNet.exe";
        public const string Version = "1.4.2";

        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "XRNet"); }
        }
        // Binary'ler Program Files altında: oraya sadece yöneticiler yazabilir.
        public static string BinDir { get { return Path.Combine(InstallDir, "bin"); } }
        /// <summary>Testlerde günlüğü başka dosyaya yönlendirmek için.</summary>
        public static string LogOverride;
        public static string LogFile { get { return LogOverride ?? Path.Combine(DataDir, "log.txt"); } }
        /// <summary>Testlerde Program Files yerine kullanılacak klasör.</summary>
        internal static string InstallOverride;
        public static string InstallDir
        {
            get { return InstallOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName); }
        }
        public static string InstalledExe { get { return Path.Combine(InstallDir, ExeName); } }

        public static void Ensure()
        {
            try { Directory.CreateDirectory(DataDir); } catch { }
        }
    }

    /// <summary>Basit, iş parçacığı güvenli günlük. UI'a olay olarak, diske dosya olarak yazar.</summary>
    internal static class Log
    {
        private static readonly object Sync = new object();
        private static readonly List<string> Lines = new List<string>();
        public static event Action<string> Added;

        public static void Info(string fmt, params object[] args)
        {
            string msg = args.Length == 0 ? fmt : string.Format(fmt, args);
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            lock (Sync)
            {
                Lines.Add(line);
                if (Lines.Count > 2000) Lines.RemoveRange(0, 500);
                try
                {
                    var fi = new FileInfo(AppPaths.LogFile);
                    if (fi.Exists && fi.Length > 1024 * 1024) fi.Delete();
                    File.AppendAllText(AppPaths.LogFile, DateTime.Now.ToString("yyyy-MM-dd ") + line + Environment.NewLine, Encoding.UTF8);
                }
                catch { /* günlük yazılamazsa uygulama durmasın */ }
            }
            var h = Added;
            if (h != null) h(line);
        }

        public static string[] Snapshot()
        {
            lock (Sync) { return Lines.ToArray(); }
        }
    }

    /// <summary>
    /// HKLM\SOFTWARE\XRNet altında ayar deposu. HKLM'ye sadece yöneticiler yazabildiği için
    /// yönetici olarak çalışan uygulamanın okuduğu değerler normal kullanıcı tarafından değiştirilemez.
    /// </summary>
    internal sealed class RegStore
    {
        private readonly string subKey;
        private readonly object sync = new object();

        public RegStore(string subKey) { this.subKey = @"SOFTWARE\XRNet\" + subKey; }

        private static RegistryKey Hklm()
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        public string Get(string key, string def)
        {
            try
            {
                using (var b = Hklm())
                using (var k = b.OpenSubKey(subKey, false))
                {
                    if (k == null) return def;
                    object v = k.GetValue(key);
                    return v == null ? def : v.ToString();
                }
            }
            catch { return def; }
        }

        public bool GetBool(string key, bool def)
        {
            string v = Get(key, null);
            return v == null ? def : v == "1";
        }

        public bool Has(string key) { return Get(key, null) != null; }

        public string[] Keys()
        {
            try
            {
                using (var b = Hklm())
                using (var k = b.OpenSubKey(subKey, false))
                {
                    return k == null ? new string[0] : k.GetValueNames();
                }
            }
            catch { return new string[0]; }
        }

        public bool Set(string key, string value)
        {
            lock (sync)
            {
                try
                {
                    using (var b = Hklm())
                    using (var k = b.CreateSubKey(subKey))
                    {
                        if (value == null) k.DeleteValue(key, false);
                        else k.SetValue(key, value, RegistryValueKind.String);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Info("Ayar kaydedilemedi ({0}): {1}", key, ex.Message);
                    return false;
                }
            }
        }

        public void SetBool(string key, bool value) { Set(key, value ? "1" : "0"); }
    }

    internal static class Settings
    {
        public static readonly RegStore Store = new RegStore("Settings");
        public static readonly RegStore Backup = new RegStore("Backup");
    }
    /// <summary>Gizli pencerede komut çalıştırma yardımcısı.</summary>
    internal static class Proc
    {
        public static int Run(string file, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "zaman aşımı";
                        return -2;
                    }
                    p.WaitForExit();
                    output = (outTask.Result + errTask.Result).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        public static int Run(string file, string args, int timeoutMs)
        {
            string ignored;
            return Run(file, args, timeoutMs, out ignored);
        }

        public static string System32(string exe)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);
        }

        /// <summary>PowerShell betiğini -EncodedCommand ile (tırnak derdi olmadan) çalıştırır.</summary>
        public static int PowerShell(string script, int timeoutMs, out string output)
        {
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string ps = Path.Combine(Proc.System32("WindowsPowerShell"), @"v1.0\powershell.exe");
            return Run(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc, timeoutMs, out output);
        }
    }

    /// <summary>
    /// Kill-on-close job nesnesi: XR Net kapanırsa (çökse bile) goodbyedpi.exe de kapanır.
    /// </summary>
    internal sealed class ChildJob : IDisposable
    {
        private IntPtr handle;

        public ChildJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(handle, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)len);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        public void Add(Process p)
        {
            if (handle != IntPtr.Zero)
            {
                try { AssignProcessToJobObject(handle, p.Handle); } catch { }
            }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
    }
}
