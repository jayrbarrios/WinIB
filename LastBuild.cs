using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WinImageDriverIntegrator
{
    // Persisted summary of the most recent successful build, shown on the Home dashboard.
    // Stored under %ProgramData%\WinImageDriverIntegrator so it survives restarts.
    public static class LastBuild
    {
        public static bool HasBuild { get; private set; }
        public static string Output { get; private set; }
        public static int Drivers { get; private set; }
        public static bool Provisioning { get; private set; }
        public static int Editions { get; private set; }
        public static DateTime WhenUtc { get; private set; }

        static LastBuild() { Output = ""; Load(); }

        private static string PathFile()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "WinImageDriverIntegrator", "last-build.txt");
        }

        public static void Record(string output, int drivers, bool provisioning, int editions)
        {
            Output = output ?? "";
            Drivers = drivers;
            Provisioning = provisioning;
            Editions = editions;
            WhenUtc = DateTime.UtcNow;
            HasBuild = true;
            Save();
        }

        private static void Load()
        {
            try
            {
                string p = PathFile();
                if (!File.Exists(p)) return;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(p))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) map[line.Substring(0, i)] = line.Substring(i + 1);
                }
                string v; int n; bool b; long t;
                if (map.TryGetValue("output", out v)) Output = v;
                if (map.TryGetValue("drivers", out v) && int.TryParse(v, out n)) Drivers = n;
                if (map.TryGetValue("provisioning", out v) && bool.TryParse(v, out b)) Provisioning = b;
                if (map.TryGetValue("editions", out v) && int.TryParse(v, out n)) Editions = n;
                if (map.TryGetValue("whenUtc", out v) && long.TryParse(v, out t))
                    WhenUtc = new DateTime(t, DateTimeKind.Utc);
                HasBuild = !string.IsNullOrEmpty(Output);
            }
            catch { }
        }

        private static void Save()
        {
            try
            {
                string p = PathFile();
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                var sb = new StringBuilder();
                sb.AppendLine("output=" + Output);
                sb.AppendLine("drivers=" + Drivers);
                sb.AppendLine("provisioning=" + Provisioning);
                sb.AppendLine("editions=" + Editions);
                sb.AppendLine("whenUtc=" + WhenUtc.Ticks);
                File.WriteAllText(p, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
