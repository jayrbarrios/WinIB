using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WinImageDriverIntegrator
{
    // One saved build, with a copy of its full log on disk.
    public sealed class BuildRecord
    {
        public DateTime WhenUtc;
        public string Output = "";
        public int Drivers;
        public bool Provisioning;
        public int Editions;
        public bool Success;
        public string LogFile = "";   // full path to the saved log copy in app-data

        // Friendly one-line label for the Recent builds list.
        public string Label
        {
            get
            {
                return WhenUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm")
                     + "  \u00B7  " + Drivers + " drivers"
                     + "  \u00B7  " + (Success ? "OK" : "failed");
            }
        }
    }

    // Persisted ring-buffer of the last N builds. The Home card already keeps a one-line summary
    // (LastBuild); this keeps the actual log text for the last few builds so the Log page can load
    // and show them after a restart - fixing the "View Log shows blank" gap. Every build already
    // writes a log to its working folder; here we keep a self-contained copy under app-data so the
    // history survives even if the working folder is cleaned up.
    // Stored under %ProgramData%\WinImageDriverIntegrator (survives restarts; the app runs elevated).
    public static class BuildHistory
    {
        private const int MaxEntries = 10;
        private static readonly List<BuildRecord> _items = new List<BuildRecord>();
        private static readonly object _gate = new object();

        public static event Action Changed;

        static BuildHistory() { Load(); }

        // Newest first.
        public static IList<BuildRecord> Items
        {
            get { lock (_gate) { return new List<BuildRecord>(_items); } }
        }

        private static string Dir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "WinImageDriverIntegrator");
        }
        private static string LogsDir() { return Path.Combine(Dir(), "logs"); }
        private static string IndexFile() { return Path.Combine(Dir(), "build-history.txt"); }

        // Save a build's log to app-data and prepend a history entry, pruning to the last MaxEntries.
        public static BuildRecord Record(string output, int drivers, bool provisioning,
                                         int editions, bool success, string logText)
        {
            var rec = new BuildRecord
            {
                WhenUtc = DateTime.UtcNow,
                Output = output ?? "",
                Drivers = drivers,
                Provisioning = provisioning,
                Editions = editions,
                Success = success
            };

            try
            {
                Directory.CreateDirectory(LogsDir());
                string full = Path.Combine(LogsDir(), "build-" + rec.WhenUtc.Ticks + ".log");
                File.WriteAllText(full, logText ?? "", new UTF8Encoding(false));
                rec.LogFile = full;
            }
            catch { rec.LogFile = ""; }

            lock (_gate)
            {
                _items.Insert(0, rec);
                while (_items.Count > MaxEntries)
                {
                    var old = _items[_items.Count - 1];
                    _items.RemoveAt(_items.Count - 1);
                    try { if (!string.IsNullOrEmpty(old.LogFile) && File.Exists(old.LogFile)) File.Delete(old.LogFile); }
                    catch { }
                }
                Save();
            }

            var h = Changed; if (h != null) { try { h(); } catch { } }
            return rec;
        }

        // Read a saved log's text. Returns null if the file is missing or unreadable.
        public static string ReadLog(BuildRecord r)
        {
            try
            {
                if (r != null && !string.IsNullOrEmpty(r.LogFile) && File.Exists(r.LogFile))
                    return File.ReadAllText(r.LogFile);
            }
            catch { }
            return null;
        }

        private static void Load()
        {
            try
            {
                string p = IndexFile();
                if (!File.Exists(p)) return;
                lock (_gate)
                {
                    _items.Clear();
                    foreach (var line in File.ReadAllLines(p))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var f = line.Split('\t');
                        if (f.Length < 7) continue;
                        long ticks; int dr; int ed; bool prov; bool ok;
                        long.TryParse(f[0], out ticks);
                        int.TryParse(f[2], out dr);
                        bool.TryParse(f[3], out prov);
                        int.TryParse(f[4], out ed);
                        bool.TryParse(f[5], out ok);
                        _items.Add(new BuildRecord
                        {
                            WhenUtc = new DateTime(ticks, DateTimeKind.Utc),
                            Output = f[1],
                            Drivers = dr,
                            Provisioning = prov,
                            Editions = ed,
                            Success = ok,
                            LogFile = f[6]
                        });
                    }
                    if (_items.Count > MaxEntries) _items.RemoveRange(MaxEntries, _items.Count - MaxEntries);
                }
            }
            catch { }
        }

        // Tab-delimited, one record per line, newest first. (ISO names never contain tabs.)
        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder();
                foreach (var r in _items)
                {
                    string outp = (r.Output ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                    sb.Append(r.WhenUtc.Ticks).Append('\t')
                      .Append(outp).Append('\t')
                      .Append(r.Drivers).Append('\t')
                      .Append(r.Provisioning).Append('\t')
                      .Append(r.Editions).Append('\t')
                      .Append(r.Success).Append('\t')
                      .Append(r.LogFile ?? "")
                      .Append('\n');
                }
                File.WriteAllText(IndexFile(), sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
