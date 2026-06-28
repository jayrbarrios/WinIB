using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinImageDriverIntegrator.Engine
{
    public enum TargetKind { RunningOS, OfflineWim, Iso }

    /// <summary>Optional image-provisioning settings (ISO / offline-WIM targets only).</summary>
    public sealed class ProvisioningOptions
    {
        public bool Enabled;

        // Local admin account + OOBE
        public bool CreateAdmin = true;
        public string AdminUser = "DemoAdmin";
        public bool BlankPassword = true;
        public bool BypassOobe = true;
        public bool AutoLogon = true;

        // Regional (optional) - UI language stays en-US unless a language pack is added
        public string Locale = "";     // UserLocale / SystemLocale, e.g. "en-SG"
        public string Keyboard = "";   // InputLocale, e.g. "0409:00000409"

        // Optional payloads
        public string WallpaperPath = "";
        public string BgInfoSourceDir = "";
        public string WifiProfilePath = "";   // exported .xml (netsh, key=clear) or a folder of .xml
        public string WifiScriptPath = "";    // .ps1, e.g. Set-DellProAX211WifiProfile.ps1

        // Microsoft 365 Apps - downloaded from Microsoft's CDN and installed silently at first
        // boot via the Office Deployment Tool (ODT). No local source needed; target needs internet.
        public bool OfficeInstall = false;
        public string OfficeProductId = "O365ProPlusRetail";  // or O365BusinessRetail
        public string OfficeChannel = "Current";              // Current | MonthlyEnterprise | SemiAnnual
        public string OfficeEdition = "64";                   // 64 | 32

        // Windows Update slipstream. Apply offline update packages (.msu/.cab) to the image via DISM.
        // Auto mode downloads the latest cumulative update from the Microsoft Update Catalog;
        // otherwise the packages come from WindowsUpdateDir (a folder you supply).
        public bool WindowsUpdate = false;
        public bool WindowsUpdateAuto = true;
        public string WindowsUpdateDir = "";

        // MSIX / AppX packages to provision into the image (DISM /Add-ProvisionedAppxPackage).
        public List<MsixPackage> MsixPackages = new List<MsixPackage>();

        // First-boot custom payloads & scripts (Files / Scripts tab).
        //  BootFiles   - up to 10 files/folders staged to C:\WIB\Files on the deployed PC; reachable
        //                from scripts via %WIB_FILES% (e.g. an installer or a documents folder).
        //  BootScripts - up to 10 .ps1 scripts staged to C:\WIB\Scripts and run IN ORDER (daisy-chained,
        //                each waits for the previous) from SetupComplete.cmd at first boot.
        public List<string> BootFiles = new List<string>();
        public List<string> BootScripts = new List<string>();

        // Inject the storage-controller drivers into the boot/Setup image (boot.wim, both indexes) so
        // WinPE/Setup can see the disk on machines with Intel RST/VMD RAID enabled. ISO target only.
        public bool ServiceBootImage = false;

        // Enable the .NET Framework 3.5 (which carries 2.0/3.0) optional feature in the image, offline,
        // at build time. .NET 4.x is already in-box on Win11 so only 3.5 is worth handling. Enabled via
        // DISM /Enable-Feature against the ISO's sources\sxs payload (no first-boot Windows Update fetch).
        // Needs that sxs payload, so it's an ISO-source feature; offline WIM/ESD without sxs is skipped.
        public bool EnableNetFx3 = false;

        // Download the latest supported Visual C++ v14 Redistributables (shared across VS 2015-2026) on
        // the build PC and stage a silent first-boot install. VC++ redists are installers, not DISM
        // payloads, so they can't be injected offline - they run once at first boot via SetupComplete.
        // x64 + x86 always; ARM64 optional. Needs internet on the build PC, like the Windows Update auto path.
        public bool IncludeVcRedist = false;
        public bool VcRedistArm64 = false;

        // Partition layout for a clean ISO install (ISO target only). "default" = let Windows Setup
        // manage it; "dell" = Dell Ready Image style (1500 MB ESP + recovery); "standard" = a leaner
        // UEFI layout (500 MB ESP + recovery). Non-default layouts WIPE disk 0 and run Setup unattended.
        public string PartitionLayout = "default";

        // Optional Windows product key applied to the installed OS (specialize pass). Empty = leave the
        // image as-is (the right choice for KMS / Active Directory activation, which needs no key here).
        // Note: this is written in plaintext into the answer file - use only keys you're licensed for.
        public string ProductKey = "";

        public bool AnyUnattend
        {
            get
            {
                return CreateAdmin || BypassOobe ||
                       !string.IsNullOrWhiteSpace(Locale) || !string.IsNullOrWhiteSpace(Keyboard) ||
                       !string.IsNullOrWhiteSpace(ProductKey);
            }
        }
    }

    /// <summary>Optional removal of in-box provisioned appx packages (vanilla/corporate image).</summary>
    public sealed class DebloatOptions
    {
        public bool Enabled;
        // Match by DisplayName or PackageName prefix, e.g. "Microsoft.XboxGamingOverlay", "king.com.CandyCrushSaga".
        public List<string> RemovePrefixes = new List<string>();

        // Stop Windows from silently re-installing promoted Store apps (WhatsApp, Spotify, Instagram, etc.)
        // on first internet connection via the Content Delivery Manager. Seeds the default-user hive +
        // the CloudContent machine policy in the offline image. Independent of the appx-removal list above.
        public bool BlockConsumerApps;
    }

    public sealed class InjectionOptions
    {
        public bool SourceOnline = true;
        public List<DriverPack> Packs = new List<DriverPack>();   // online
        public List<string> LocalPaths = new List<string>();      // local (folder / .zip / .cab)

        public TargetKind Target = TargetKind.RunningOS;
        public string ImagePath;                                   // WIM/ESD or ISO
        public List<WimImageInfo> Editions = new List<WimImageInfo>(); // for OfflineWim / Iso
        public string OutputIso;                                   // derived for Iso target

        public string Comment = "";
        public string CacheRoot;
        public bool Force;
        public ProvisioningOptions Provision;   // null = no provisioning
        public DebloatOptions Debloat;          // null = no app removal

        // Path to the ISO's .NET 3.5 payload (sources\sxs), set during an ISO build so NetFx3 can be
        // enabled offline. Empty for offline WIM/ESD targets (no sxs available -> NetFx3 is skipped).
        public string SxsSource;
    }

    /// <summary>Acquires driver packs and injects them via dism.exe; supports ISO repackaging.</summary>
    public sealed class DriverInjector
    {
        public const string Version = "1.1";

        // -1 reported as progress means "indeterminate".
        public IProgress<int> ProgressPct;
        public IProgress<string> LogLine;
        public IProgress<string> StatusLine;   // status-bar-only updates (no log append)

        public string LastDismLog { get; private set; }
        public string LastOperationLog { get; private set; }
        public string CacheRoot;   // working folder root (set by the UI; may be redirected off C:)
        public int DriversInjected; // total .inf files across the resolved driver folders

        private static readonly Regex PctRx = new Regex("(\\d{1,3}(?:\\.\\d+)?)%", RegexOptions.Compiled);
        private StreamWriter _op;

        private void Prog(int p) { if (ProgressPct != null) ProgressPct.Report(p); }
        private void Status(string m)
        {
            if (StatusLine != null) StatusLine.Report(m);
            else if (LogLine != null) LogLine.Report(m);
        }

        private void Log(string m)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m;
            try { if (_op != null) _op.WriteLine(line); } catch { }
            if (LogLine != null) LogLine.Report(m);
        }

        // ---------------------------------------------------------------- run
        public Task RunAsync(InjectionOptions o, CancellationToken ct = default(CancellationToken))
        {
            if (o == null) throw new ArgumentNullException("o");

            // Run EVERYTHING off the UI thread. Extraction + DISM + ISO work are
            // CPU/IO-bound and synchronous; keeping them here would freeze the window.
            return Task.Run(async () =>
            {
                if (string.IsNullOrWhiteSpace(o.CacheRoot))
                    o.CacheRoot = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "WinImageDriverIntegrator");

                Directory.CreateDirectory(o.CacheRoot);
                string logDir = Path.Combine(o.CacheRoot, "logs");
                Directory.CreateDirectory(logDir);
                string ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                LastDismLog = Path.Combine(logDir, "dism-" + ts + ".log");
                LastOperationLog = Path.Combine(logDir, "operation-" + ts + ".log");

                OpenOpLog(LastOperationLog, o);
                var sw = Stopwatch.StartNew();
                try
                {
                    PruneStaleExtractions(o.CacheRoot);
                    var folders = await ResolveDriverFoldersAsync(o, ct);
                    Log("Driver packs ready: " + folders.Count);
                    DriversInjected = 0;
                    foreach (var f in folders)
                    {
                        try { DriversInjected += Directory.EnumerateFiles(f, "*.inf", SearchOption.AllDirectories).Count(); }
                        catch { }
                    }

                    switch (o.Target)
                    {
                        case TargetKind.RunningOS:
                            InjectOnlineCore(folders, ct);
                            break;
                        case TargetKind.OfflineWim:
                            ServiceWimCore(o.ImagePath, o.Editions, folders, o.CacheRoot, o, ct);
                            break;
                        case TargetKind.Iso:
                            ServiceIsoCore(o, folders, ct);
                            break;
                    }

                    Prog(100);
                    sw.Stop();
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "All operations completed successfully in {0:n0}s.", sw.Elapsed.TotalSeconds));

                    if (o.Target == TargetKind.Iso && !string.IsNullOrEmpty(o.OutputIso))
                    {
                        try { File.Copy(LastOperationLog, Path.ChangeExtension(o.OutputIso, ".log"), true); } catch { }
                    }

                    try
                    {
                        RemoveTransientWorkingFolders(o.CacheRoot);
                        Log("Cleaned up temporary working folders (mount, extracted, ISO staging); kept the download cache.");
                    }
                    catch { }
                }
                catch (Exception ex)
                {
                    Log("FAILED: " + ex.Message);
                    throw;
                }
                finally
                {
                    CloseOpLog();
                }
            }, ct);
        }

        /// <summary>Cancel-time cleanup: sweep DISM mounts and remove leftover working folders.</summary>
        public Task CleanupMountsAsync()
        {
            return Task.Run(() =>
            {
                string cacheRoot = !string.IsNullOrEmpty(CacheRoot)
                    ? CacheRoot
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "WinImageDriverIntegrator");
                try
                {
                    if (LogLine != null) LogLine.Report("Running DISM mount cleanup (/Cleanup-Mountpoints) ...");
                    RunProcess("dism.exe", "/Cleanup-Mountpoints", false, CancellationToken.None);

                    if (LogLine != null) LogLine.Report("Removing leftover working folders ...");
                    RemoveTransientWorkingFolders(cacheRoot);

                    if (LogLine != null) LogLine.Report("Cleanup complete (mounts swept, temp folders removed, .zip cache kept).");
                }
                catch (Exception ex)
                {
                    if (LogLine != null) LogLine.Report("Cleanup error: " + ex.Message);
                }
            });
        }

        // At build start, clear any leftover *_extracted folders from a previous (possibly
        // force-closed) session so the download folder stays tidy. The cached .zip files and the
        // cache index are kept; packs are re-extracted fresh for this build.
        private void PruneStaleExtractions(string cacheRoot)
        {
            try
            {
                if (string.IsNullOrEmpty(cacheRoot)) return;
                string dl = Path.Combine(cacheRoot, "downloads");
                if (!Directory.Exists(dl)) return;
                var stale = Directory.EnumerateDirectories(dl, "*_extracted").ToList();
                if (stale.Count == 0) return;
                Log("Clearing " + stale.Count + " leftover extracted folder(s) from a previous session ...");
                foreach (var d in stale) ForceDeleteDir(d);
            }
            catch { }
        }

        // Remove the transient build folders (mount, extracted, iso-staging) while keeping the
        // cached .zip downloads under \downloads. Used on success and during cancel cleanup.
        private void RemoveTransientWorkingFolders(string cacheRoot)
        {
            if (string.IsNullOrEmpty(cacheRoot)) return;
            ForceDeleteDir(Path.Combine(cacheRoot, "mount"));
            if (Directory.Exists(cacheRoot))
            {
                foreach (var d in Directory.EnumerateDirectories(cacheRoot, "iso-staging-*"))
                    ForceDeleteDir(d);
            }
            string dl = Path.Combine(cacheRoot, "downloads");
            if (Directory.Exists(dl))
                foreach (var d in Directory.EnumerateDirectories(dl, "*_extracted"))
                    ForceDeleteDir(d);
            string ex = Path.Combine(cacheRoot, "extracted");
            if (Directory.Exists(ex))
                ForceDeleteDir(ex);
            string wu = Path.Combine(cacheRoot, "wu-download");
            if (Directory.Exists(wu))
                ForceDeleteDir(wu);
            string wux = Path.Combine(cacheRoot, "wu-expand");
            if (Directory.Exists(wux))
                ForceDeleteDir(wux);
        }

        // Delete a directory tree even when it contains read-only files (ISO content was read-only).
        private static void ForceDeleteDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
            }
            catch { }
            try { Directory.Delete(dir, true); } catch { }
            if (Directory.Exists(dir))
            {
                // Long paths (the Windows 'sources' tree) or a transient AV lock can defeat
                // .NET's recursive delete; rd tolerates both. This is why staging used to linger.
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c rd /s /q \"" + dir + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                    };
                    using (var p = System.Diagnostics.Process.Start(psi))
                    {
                        if (p != null) p.WaitForExit(120000);
                    }
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- operation log
        private void OpenOpLog(string path, InjectionOptions o)
        {
            try
            {
                _op = new StreamWriter(path, false) { AutoFlush = true };
                var id = DellCatalog.GetIdentity();
                _op.WriteLine("==================================================================");
                _op.WriteLine(" Window Image Builder (Community)  v" + Version + "  -  operation log");
                _op.WriteLine(" " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                _op.WriteLine("==================================================================");
                _op.WriteLine(" Machine    : " + id.Manufacturer + " " + id.Model + "  (SKU " + id.Sku + ")");
                if (o.Packs != null && o.Packs.Count > 0)
                {
                    _op.WriteLine(" Online     : Dell catalog");
                    foreach (var p in o.Packs) _op.WriteLine("     pack   : " + p.FileName + "  (" + p.Label + ")");
                }
                if (o.LocalPaths != null && o.LocalPaths.Count > 0)
                {
                    _op.WriteLine(" Local      : drive sources");
                    foreach (var p in o.LocalPaths) _op.WriteLine("     pack   : " + p);
                }
                _op.WriteLine(" Target     : " + o.Target);
                if (o.Target != TargetKind.RunningOS)
                {
                    _op.WriteLine(" Image      : " + o.ImagePath);
                    foreach (var e in o.Editions) _op.WriteLine("     edition: " + e);
                }
                if (!string.IsNullOrWhiteSpace(o.Comment))
                {
                    _op.WriteLine(" Comment    :");
                    foreach (var ln in o.Comment.Replace("\r", "").Split('\n')) _op.WriteLine("     | " + ln);
                }
                _op.WriteLine(" DISM log   : " + LastDismLog);
                _op.WriteLine("------------------------------------------------------------------");
            }
            catch { _op = null; }
        }

        private void CloseOpLog()
        {
            try { if (_op != null) { _op.Flush(); _op.Dispose(); } } catch { }
            _op = null;
        }

        // ---------------------------------------------------------------- resolve packs
        private async Task<List<string>> ResolveDriverFoldersAsync(InjectionOptions o, CancellationToken ct)
        {
            var folders = new List<string>();

            // Online Dell packs (download + extract), if any were selected.
            if (o.Packs != null && o.Packs.Count > 0)
            {
                foreach (var p in o.Packs)
                {
                    Log("Acquiring online pack: " + p.FileName);
                    folders.Add(await GetPackByDownloadAsync(p, o.CacheRoot, o.Force, ct));
                }
            }

            // Local sources (folder / .zip / .cab), if any were added. Both can be used together.
            if (o.LocalPaths != null && o.LocalPaths.Count > 0)
            {
                foreach (var path in o.LocalPaths)
                {
                    Prog(-1);
                    folders.Add(ExpandPack(path, null, o.Force));
                }
            }

            if (folders.Count == 0)
                throw new Exception("No driver sources were provided (pick online packs and/or local folders).");

            return folders;
        }

        // ---------------------------------------------------------------- download
        private async Task<string> GetPackByDownloadAsync(DriverPack pack, string cacheRoot, bool force, CancellationToken ct)
        {
            string dlDir = Path.Combine(cacheRoot, "downloads");
            Directory.CreateDirectory(dlDir);
            string zip = Path.Combine(dlDir, pack.FileName);
            string exDir = Path.Combine(cacheRoot, "extracted", Path.GetFileNameWithoutExtension(pack.FileName));

            // Freshness: if this model was downloaded before at an older revision, drop the stale
            // copy (download + extracted) so we pull the revision the catalog lists now.
            PruneStaleModelDownloads(dlDir, cacheRoot, pack);

            // If the exact (latest) file is already cached, reuse it - unless it looks truncated
            // (recorded size doesn't match) or the user forced a rebuild.
            long recordedSize = RecordedSizeFor(dlDir, pack);
            bool haveCurrent = File.Exists(zip) && !force;
            if (haveCurrent && recordedSize > 0 && new FileInfo(zip).Length != recordedSize)
            {
                Log("Cached download for " + pack.FileName + " looks incomplete - re-downloading.");
                haveCurrent = false;
            }

            if (haveCurrent)
            {
                Log("Using cached download" +
                    (string.IsNullOrEmpty(pack.Revision) ? "" : " (latest revision " + pack.Revision + ")") +
                    ": " + pack.FileName);
            }
            else
            {
                if (force && File.Exists(zip)) { try { File.Delete(zip); } catch { } }
                Log("Downloading " + pack.FileName + " ...");
                Prog(0);
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

                await DownloadResumableAsync(pack, zip, ct);
                Log(string.Format(CultureInfo.InvariantCulture, "Downloaded {0:n1} MB", new FileInfo(zip).Length / 1048576.0));
            }

            // Record what we now have for this model so the next run can compare revisions.
            UpdateCacheIndex(dlDir, pack, File.Exists(zip) ? new FileInfo(zip).Length : 0);

            Prog(-1);
            return ExpandPack(zip, exDir, force, pack.Vendor);
        }

        // ---- driver download cache index (downloads\.cache-index.txt) ----
        // One TSV line per model: key \t fileName \t revision \t size \t url. The key is OS+Family,
        // which is stable across revisions, so we can tell when a newer revision has shipped.
        private static string ModelKey(DriverPack p)
        {
            string fam = string.IsNullOrWhiteSpace(p.Family) ? (p.FileName ?? "") : p.Family;
            return ((p.OS ?? "") + "|" + fam).ToLowerInvariant();
        }

        private static string CacheIndexPath(string dlDir) { return Path.Combine(dlDir, ".cache-index.txt"); }

        private static Dictionary<string, string[]> LoadCacheIndex(string dlDir)
        {
            var d = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            string path = CacheIndexPath(dlDir);
            if (!File.Exists(path)) return d;
            try
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line) || line[0] == '#') continue;
                    var f = line.Split('\t');
                    if (f.Length >= 2) d[f[0]] = f;
                }
            }
            catch { }
            return d;
        }

        private static void SaveCacheIndex(string dlDir, Dictionary<string, string[]> d)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# Window Image Builder - driver download cache index (model -> latest revision)");
                foreach (var kv in d) sb.AppendLine(string.Join("\t", kv.Value));
                File.WriteAllText(CacheIndexPath(dlDir), sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        private static long RecordedSizeFor(string dlDir, DriverPack pack)
        {
            string[] cur;
            if (LoadCacheIndex(dlDir).TryGetValue(ModelKey(pack), out cur) && cur.Length >= 4 &&
                string.Equals(cur[1], pack.FileName, StringComparison.OrdinalIgnoreCase))
            {
                long s;
                if (long.TryParse(cur[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out s)) return s;
            }
            return 0;
        }

        private void UpdateCacheIndex(string dlDir, DriverPack pack, long size)
        {
            var d = LoadCacheIndex(dlDir);
            string key = ModelKey(pack);
            d[key] = new[] { key, pack.FileName ?? "", pack.Revision ?? "",
                             size.ToString(CultureInfo.InvariantCulture), pack.Url ?? "" };
            SaveCacheIndex(dlDir, d);
        }

        // If a different (older) revision of this model is on disk, delete its download + extracted
        // folder and forget it, so the current (latest) revision is fetched fresh.
        private void PruneStaleModelDownloads(string dlDir, string cacheRoot, DriverPack pack)
        {
            var index = LoadCacheIndex(dlDir);
            string key = ModelKey(pack);
            string[] prev;
            if (!index.TryGetValue(key, out prev) || prev.Length < 2) return;

            string prevFile = prev[1];
            string prevRev = prev.Length >= 3 ? prev[2] : "";
            if (string.IsNullOrEmpty(prevFile) ||
                string.Equals(prevFile, pack.FileName, StringComparison.OrdinalIgnoreCase))
                return; // same revision already cached - nothing stale

            try { string old = Path.Combine(dlDir, prevFile); if (File.Exists(old)) File.Delete(old); } catch { }
            try
            {
                string oldEx = Path.Combine(cacheRoot, "extracted",
                    prevFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        ? prevFile.Substring(0, prevFile.Length - 4) : prevFile);
                if (Directory.Exists(oldEx)) ForceDeleteDir(oldEx);
            }
            catch { }

            string model = string.IsNullOrEmpty(pack.Family) ? pack.FileName : pack.Family;
            Log("Newer driver revision for " + model + " (" +
                (string.IsNullOrEmpty(prevRev) ? "cached" : prevRev) + " \u2192 " +
                (string.IsNullOrEmpty(pack.Revision) ? "latest" : pack.Revision) +
                ") - removed the stale download.");

            index.Remove(key);
            SaveCacheIndex(dlDir, index);
        }

        // Resumable download: stall watchdog + HTTP Range resume + wait-for-network.
        private async Task DownloadResumableAsync(DriverPack pack, string zip, CancellationToken ct)
        {
            const int stallMs = 30000;   // no bytes for 30s => treat the link as dropped
            const int maxAttempts = 50;
            long total = -1;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                long existing = File.Exists(zip) ? new FileInfo(zip).Length : 0;

                try
                {
                    using (var http = DellCatalog.CreateClient(Timeout.InfiniteTimeSpan))
                    {
                        var req = new HttpRequestMessage(HttpMethod.Get, pack.Url);
                        if (existing > 0)
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                        {
                            if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                                return; // disk copy already has all the bytes

                            bool resuming = resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
                            if (!resuming) existing = 0; // server ignored Range -> restart clean
                            if (resp.StatusCode != System.Net.HttpStatusCode.OK && !resuming)
                                resp.EnsureSuccessStatusCode();

                            long contentLen = resp.Content.Headers.ContentLength ?? -1;
                            if (contentLen >= 0) total = existing + contentLen;

                            if (resuming && existing > 0)
                                Log(string.Format(CultureInfo.InvariantCulture, "Resuming from {0:n0} MB ...", existing / 1048576.0));

                            using (var src = await resp.Content.ReadAsStreamAsync())
                            using (var fs = new FileStream(zip, resuming ? FileMode.Append : FileMode.Create,
                                       FileAccess.Write, FileShare.None, 1 << 20, true))
                            {
                                byte[] buf = new byte[1 << 20];
                                long sum = existing;
                                var dlsw = Stopwatch.StartNew();
                                long lastReportMs = 0;
                                while (true)
                                {
                                    var readTask = src.ReadAsync(buf, 0, buf.Length, ct);
                                    var winner = await Task.WhenAny(readTask, Task.Delay(stallMs, ct));
                                    if (winner != readTask)
                                    {
                                        ObserveOrphan(readTask);
                                        throw new IOException("Download stalled (no data for " + (stallMs / 1000) + "s).");
                                    }
                                    int read = await readTask;
                                    if (read <= 0) break;
                                    await fs.WriteAsync(buf, 0, read, ct);
                                    sum += read;
                                    if (total > 0) Prog((int)(sum * 100L / total));
                                    if (dlsw.ElapsedMilliseconds - lastReportMs >= 1000)
                                    {
                                        lastReportMs = dlsw.ElapsedMilliseconds;
                                        double secs = dlsw.Elapsed.TotalSeconds;
                                        double mbps = secs > 0 ? ((sum - existing) / 1048576.0) / secs : 0;
                                        if (total > 0)
                                            Status(string.Format(CultureInfo.InvariantCulture,
                                                "Downloading {0} \u2013 {1:n0}/{2:n0} MB  ({3:n1} MB/s)",
                                                pack.FileName, sum / 1048576.0, total / 1048576.0, mbps));
                                        else
                                            Status(string.Format(CultureInfo.InvariantCulture,
                                                "Downloading {0} \u2013 {1:n0} MB  ({2:n1} MB/s)",
                                                pack.FileName, sum / 1048576.0, mbps));
                                    }
                                }
                            }
                        }
                    }
                    return; // completed
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Log("Download interrupted (attempt " + attempt + "): " + ex.Message);
                    Status("Connection lost \u2013 waiting for the network to come back\u2026");
                    Prog(-1);
                    await WaitForNetworkAsync(pack.Url, ct);
                    Status("Network is back \u2013 resuming download\u2026");
                    await Task.Delay(1000, ct);
                }
            }
            throw new Exception("Download did not complete after repeated network interruptions.");
        }

        private static void ObserveOrphan(Task t)
        {
            // Swallow the exception from a read we abandoned (stall), so it isn't "unobserved".
            t.ContinueWith(x => { var ignore = x.Exception; }, TaskScheduler.Default);
        }

        // Poll until the download host is actually reachable again (survives Wi-Fi switches).
        private async Task WaitForNetworkAsync(string url, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool nic = false;
                try { nic = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); } catch { }
                if (nic)
                {
                    try
                    {
                        // ICMP is often blocked on corporate networks, so probe over HTTP
                        // with a 1-byte ranged GET — proves we can actually reach the host.
                        using (var http = DellCatalog.CreateClient(TimeSpan.FromSeconds(10)))
                        {
                            var req = new HttpRequestMessage(HttpMethod.Get, url);
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                            using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                            {
                                if ((int)resp.StatusCode < 500) return;
                            }
                        }
                    }
                    catch { /* still down */ }
                }
                await Task.Delay(3000, ct);
            }
            ct.ThrowIfCancellationRequested();
        }

        // ---------------------------------------------------------------- extract
        private string ExpandPack(string packPath, string destRoot, bool force, string vendor = null)
        {
            if (Directory.Exists(packPath)) { Log("Using driver folder: " + packPath); return packPath; }
            if (!File.Exists(packPath)) throw new FileNotFoundException("Path not found: " + packPath);

            string ext = Path.GetExtension(packPath).ToLowerInvariant();
            if (string.IsNullOrEmpty(destRoot))
                destRoot = Path.Combine(Path.GetDirectoryName(packPath) ?? ".",
                    Path.GetFileNameWithoutExtension(packPath) + "_extracted");

            bool hasInf = Directory.Exists(destRoot) &&
                          Directory.EnumerateFiles(destRoot, "*.inf", SearchOption.AllDirectories).Any();
            if (hasInf && !force) { Log("Using cached extraction: " + destRoot); return destRoot; }

            if (Directory.Exists(destRoot)) { try { Directory.Delete(destRoot, true); } catch { } }
            Directory.CreateDirectory(destRoot);

            Log("Extracting " + Path.GetFileName(packPath) +
                (string.IsNullOrEmpty(vendor) ? "" : " (" + vendor + ")") + " ...");
            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(packPath, destRoot);
            }
            else if (ext == ".cab")
            {
                int rc = RunProcess("expand.exe", "\"" + packPath + "\" -F:* \"" + destRoot + "\"", false, CancellationToken.None);
                if (rc != 0) throw new Exception("expand.exe failed (exit " + rc + ")");
            }
            else if (ext == ".exe")
            {
                // HP SoftPaqs and Lenovo packs ship as self-extracting .exe with vendor-specific
                // silent switches. Try the vendor's switch first, then the other as a fallback.
                if (!ExtractSelfExe(packPath, destRoot, vendor))
                    throw new Exception("Self-extracting pack produced no .inf files - the silent-extract " +
                                        "switches may differ for this pack. Extract it manually and add the folder under Local drive.");
            }
            else
            {
                throw new Exception("Unsupported pack type '" + ext + "'. Use a folder, .zip, .cab, or a vendor .exe.");
            }

            int infCount = Directory.EnumerateFiles(destRoot, "*.inf", SearchOption.AllDirectories).Count();
            if (infCount == 0) throw new Exception("Extraction produced no .inf files under " + destRoot);
            Log("Extracted (" + infCount + " INF files)");
            return destRoot;
        }

        // Extract a vendor self-extracting driver pack. HP SoftPaq: "/s /e /f <dir>".
        // Lenovo SCCM pack: "/VERYSILENT /DIR=<dir> /EXTRACT=YES". Returns true once .inf files appear.
        private bool ExtractSelfExe(string exe, string destRoot, string vendor)
        {
            bool lenovo = (vendor ?? "").IndexOf("lenovo", StringComparison.OrdinalIgnoreCase) >= 0;
            var attempts = new System.Collections.Generic.List<string>();
            if (lenovo)
            {
                attempts.Add("/VERYSILENT /DIR=\"" + destRoot + "\" /EXTRACT=YES");
                attempts.Add("/s /e /f \"" + destRoot + "\"");
            }
            else // HP or unknown
            {
                attempts.Add("/s /e /f \"" + destRoot + "\"");
                attempts.Add("/VERYSILENT /DIR=\"" + destRoot + "\" /EXTRACT=YES");
            }

            foreach (var args in attempts)
            {
                Log("  running: " + Path.GetFileName(exe) + " " + args);
                try { RunProcess(exe, args, false, CancellationToken.None); } catch (Exception ex) { Log("  (extract attempt error: " + ex.Message + ")"); }
                if (Directory.EnumerateFiles(destRoot, "*.inf", SearchOption.AllDirectories).Any())
                    return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- inject (online)
        private void InjectOnlineCore(List<string> folders, CancellationToken ct)
        {
            Prog(-1);
            foreach (var f in folders)
            {
                Log("Injecting into running OS: " + f);
                int rc = RunDism("/Online /Add-Driver /Driver:\"" + f +
                                 "\" /Recurse /ForceUnsigned /LogPath:\"" + LastDismLog + "\"", ct);
                if (rc != 0) throw new Exception("Online Add-Driver failed (exit " + rc + ").");
            }
            Log("Online injection complete. A reboot is recommended.");
        }

        // ---------------------------------------------------------------- service a WIM in place
        private void ServiceWimCore(string wimPath, List<WimImageInfo> editions, List<string> folders, string cacheRoot, InjectionOptions o, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(wimPath) || !File.Exists(wimPath))
                throw new FileNotFoundException("Image not found: " + wimPath);
            if (editions == null || editions.Count == 0) throw new Exception("No editions selected.");

            foreach (var ed in editions)
            {
                string mount = Path.Combine(cacheRoot, "mount", DateTime.Now.ToString("yyyyMMddHHmmssfff"));
                Directory.CreateDirectory(mount);
                bool mounted = false;
                try
                {
                    Log("Mounting " + Path.GetFileName(wimPath) + " index " + ed.Index + " (" + ed.Name + ") ...");
                    Prog(-1);
                    int rc = RunDism("/Mount-Image /ImageFile:\"" + wimPath + "\" /Index:" + ed.Index +
                                     " /MountDir:\"" + mount + "\"", ct);
                    if (rc != 0) throw new Exception("Mount index " + ed.Index + " failed (exit " + rc + ").");
                    mounted = true;

                    foreach (var f in folders)
                    {
                        Log("  Add-Driver -> " + ed.Name + ": " + Path.GetFileName(f));
                        rc = RunDism("/Image:\"" + mount + "\" /Add-Driver /Driver:\"" + f +
                                     "\" /Recurse /ForceUnsigned /LogPath:\"" + LastDismLog + "\"", ct);
                        if (rc != 0) throw new Exception("Add-Driver failed on index " + ed.Index + " (exit " + rc + ").");
                    }

                    ApplyUpdates(mount, o, ct);
                    ApplyVcRedist(mount, o, ct);
                    ApplyProvisioning(mount, o);
                    ApplyDebloat(mount, o);
                    ApplyMsix(mount, o);
                    ApplyFeatures(mount, o, ct);

                    Log("Committing index " + ed.Index + " ...");
                    rc = RunDism("/Unmount-Image /MountDir:\"" + mount + "\" /Commit", ct);
                    if (rc != 0) throw new Exception("Unmount/Commit index " + ed.Index + " failed (exit " + rc + ").");
                    mounted = false;
                }
                catch
                {
                    if (mounted)
                    {
                        Log("Discarding mount to keep the image clean ...");
                        try { RunDism("/Unmount-Image /MountDir:\"" + mount + "\" /Discard", CancellationToken.None); } catch { }
                    }
                    throw;
                }
                finally
                {
                    try { if (Directory.Exists(mount)) Directory.Delete(mount, true); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------- Windows Update (optional)
        // Slipstream update packages (.msu / .cab) into the mounted image with DISM. In auto mode
        // the latest cumulative update is downloaded from the Microsoft Update Catalog first.
        private void ApplyUpdates(string mount, InjectionOptions o, CancellationToken ct)
        {
            var p = o != null ? o.Provision : null;
            if (p == null || !p.WindowsUpdate) return;

            string root = !string.IsNullOrEmpty(o.CacheRoot)
                ? o.CacheRoot
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                               "WinImageDriverIntegrator");

            string folder;
            if (p.WindowsUpdateAuto)
            {
                string product, displayVersion, build;
                DetectImageVersion(mount, out product, out displayVersion, out build);
                Log("Windows Update: image detected as " + product +
                    (string.IsNullOrEmpty(displayVersion) ? "" : " " + displayVersion) +
                    (string.IsNullOrEmpty(build) ? "" : " (build " + build + ")") + ".");

                string dest = Path.Combine(root, "wu-download");
                try { if (Directory.Exists(dest)) ForceDeleteDir(dest); } catch { }
                Directory.CreateDirectory(dest);

                Log("Looking up the latest cumulative update on the Microsoft Update Catalog ...");
                System.Collections.Generic.List<string> files;
                try
                {
                    var cat = new WindowsUpdateCatalog();
                    files = cat.DownloadLatestCumulative(product, displayVersion, build, dest,
                        s => Log(s), () => ct.IsCancellationRequested);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Log("Windows Update auto-download failed: " + ex.Message);
                    files = new System.Collections.Generic.List<string>();
                }

                if (files.Count == 0)
                {
                    if (!string.IsNullOrWhiteSpace(p.WindowsUpdateDir) && Directory.Exists(p.WindowsUpdateDir))
                    {
                        Log("Falling back to the update package folder you set.");
                        folder = p.WindowsUpdateDir;
                    }
                    else
                    {
                        Log("Windows Update: nothing downloaded and no fallback folder set - skipped. " +
                            "The deployed PC will still get updates from Windows Update normally.");
                        return;
                    }
                }
                else
                {
                    folder = dest;
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(p.WindowsUpdateDir) || !Directory.Exists(p.WindowsUpdateDir))
                {
                    Log("Windows Update: no package folder set - skipped.");
                    return;
                }
                folder = p.WindowsUpdateDir;
            }

            var pkgs = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(x => x.EndsWith(".msu", StringComparison.OrdinalIgnoreCase) ||
                            x.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (pkgs.Count == 0)
            {
                Log("Windows Update: no .msu/.cab packages in " + folder + " - skipped.");
                return;
            }

            Log("Applying " + pkgs.Count + " Windows update package(s) ...");

            // Applying a .msu directly to an offline image fails with "An error occurred applying the
            // Unattend.xml file from the .msu package" (0x80070228). Expand each .msu into its own folder
            // (keeping the .cab AND its .psf payload together) and apply the .cab - DISM picks up the .psf
            // from the same folder. WSUSSCAN.cab is an offline-scan file, not installable.
            string expandRoot = Path.Combine(root, "wu-expand");
            try { if (Directory.Exists(expandRoot)) ForceDeleteDir(expandRoot); } catch { }
            Directory.CreateDirectory(expandRoot);

            var cabs = new System.Collections.Generic.List<string>();
            foreach (var pkg in pkgs)
            {
                if (pkg.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
                {
                    string cn = Path.GetFileName(pkg);
                    if (!cn.Equals("WSUSSCAN.cab", StringComparison.OrdinalIgnoreCase)) cabs.Add(pkg);
                    continue;
                }

                // Extract into a per-package subfolder using the same expand syntax the driver-pack
                // extractor uses (source first, -F:* to pull every member, including the .psf).
                string sub = Path.Combine(expandRoot, Path.GetFileNameWithoutExtension(pkg));
                Directory.CreateDirectory(sub);
                Log("  Expanding " + Path.GetFileName(pkg) + " ...");
                int xrc = RunProcess("expand.exe", "\"" + pkg + "\" -F:* \"" + sub + "\"", false, ct);
                if (xrc != 0) { Log("  (expand returned " + xrc + " for " + Path.GetFileName(pkg) + ")"); continue; }

                var extracted = Directory.EnumerateFiles(sub, "*.*", SearchOption.AllDirectories)
                                         .Select(Path.GetFileName).ToList();
                Log("    extracted: " + (extracted.Count == 0 ? "(nothing)" : string.Join(", ", extracted)));

                foreach (var c in Directory.EnumerateFiles(sub, "*.cab", SearchOption.AllDirectories))
                {
                    string cn = Path.GetFileName(c);
                    if (cn.Equals("WSUSSCAN.cab", StringComparison.OrdinalIgnoreCase)) continue;
                    cabs.Add(c);
                }
            }

            // Apply smallest-first so the servicing-stack update (SSU) precedes the cumulative (LCU).
            cabs = cabs.OrderBy(f => SafeFileLength(f)).ToList();
            if (cabs.Count == 0)
            {
                Log("WARNING: no installable update .cab found after expansion - updates were not applied. " +
                    "The image was still built with drivers and provisioning.");
                return;
            }

            Log("Installing " + cabs.Count + " update package(s) (SSU before LCU): " +
                string.Join(", ", cabs.Select(Path.GetFileName)));
            var sb = new StringBuilder();
            sb.Append("/Image:\"").Append(mount).Append("\" /Add-Package");
            foreach (var f in cabs) sb.Append(" /PackagePath:\"").Append(f).Append("\"");
            sb.Append(" /LogPath:\"").Append(LastDismLog).Append("\"");
            int rc = RunDism(sb.ToString(), ct);
            if (rc != 0)
            {
                // Non-fatal: a good driver + provisioning build shouldn't be discarded if updates hiccup.
                Log("WARNING: Windows Update step failed (exit " + rc + "). The image was built WITHOUT the " +
                    "updates - drivers and provisioning were still applied. See the DISM log for details.");
                return;
            }
            Log("Windows updates applied.");
        }

        // Read the offline image's Windows build from ntoskrnl.exe and map it to a release (24H2, etc.).
        private void DetectImageVersion(string mount, out string product, out string displayVersion, out string build)
        {
            product = "Windows 11";
            displayVersion = "";
            build = "";
            try
            {
                string nt = Path.Combine(mount, "Windows", "System32", "ntoskrnl.exe");
                if (File.Exists(nt))
                {
                    var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(nt);
                    build = fvi.FileBuildPart.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch { }

            int b;
            if (int.TryParse(build, out b))
            {
                product = b >= 22000 ? "Windows 11" : "Windows 10";
                displayVersion = MapBuildToVersion(b);
            }
        }

        private static long SafeFileLength(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return 0; }
        }

        private static string MapBuildToVersion(int build)
        {
            switch (build)
            {
                case 26200: return "25H2";
                case 26100: return "24H2";
                case 22631: return "23H2";
                case 22621: return "22H2";   // Windows 11
                case 22000: return "21H2";   // Windows 11
                case 19045: return "22H2";   // Windows 10
                case 19044: return "21H2";   // Windows 10
                default: return "";
            }
        }

        // ---------------------------------------------------------------- Visual C++ runtimes (optional)
        // Download the latest supported Visual C++ v14 Redistributables on the build PC, stage them into
        // the image, and wire a silent first-boot install via SetupComplete. The redists are installers
        // (not DISM payloads), so they must run once on the deployed PC - they can't be injected offline.
        // The aka.ms/vc14 permalinks always serve the latest supported v14, binary-compatible back to
        // VS 2015. Needs internet on the build PC; a failed download is logged and skipped, not fatal.
        private void ApplyVcRedist(string mount, InjectionOptions o, CancellationToken ct)
        {
            var p = o != null ? o.Provision : null;
            if (p == null || !p.IncludeVcRedist) return;

            var items = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("vc_redist.x64.exe", "https://aka.ms/vc14/vc_redist.x64.exe"),
                new KeyValuePair<string, string>("vc_redist.x86.exe", "https://aka.ms/vc14/vc_redist.x86.exe"),
            };
            if (p.VcRedistArm64)
                items.Add(new KeyValuePair<string, string>("vc_redist.arm64.exe", "https://aka.ms/vc14/vc_redist.arm64.exe"));

            string root = !string.IsNullOrEmpty(o.CacheRoot)
                ? o.CacheRoot
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                               "WinImageDriverIntegrator");
            string cache = Path.Combine(root, "vcredist-cache");
            Directory.CreateDirectory(cache);

            Log("Visual C++ runtimes: fetching the latest supported v14 redistributable(s) ...");
            var staged = new List<string>();
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();
                string dest = Path.Combine(cache, it.Key);
                try
                {
                    Log("  downloading " + it.Key + " ...");
                    SimpleDownloader.DownloadAsync(it.Value, dest, _ => { }, s => { }, ct).GetAwaiter().GetResult();
                    if (File.Exists(dest) && new FileInfo(dest).Length > 0)
                        staged.Add(dest);
                    else
                        Log("  " + it.Key + ": download produced no file - skipped.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Log("  " + it.Key + ": download failed (" + ex.Message + ") - skipped.");
                }
            }

            if (staged.Count == 0)
            {
                Log("Visual C++ runtimes: nothing downloaded (no internet on the build PC?) - skipped. " +
                    "You can still add the redists manually via Files / Scripts.");
                return;
            }

            // Stage the EXEs into the image so they persist on the deployed PC.
            string filesDir = Path.Combine(mount, "WIB", "Files", "VCRedist");
            Directory.CreateDirectory(filesDir);
            foreach (string f in staged)
                File.Copy(f, Path.Combine(filesDir, Path.GetFileName(f)), true);

            // Write the first-boot installer script and wire it into SetupComplete (runs as SYSTEM,
            // after drivers/networking are up). Placed before custom Files/Scripts so the runtimes are a
            // prerequisite that's already present when any user script runs.
            string scriptsDir = Path.Combine(mount, "Windows", "Setup", "Scripts");
            string vcDir = Path.Combine(scriptsDir, "VCRedist");
            Directory.CreateDirectory(vcDir);
            File.WriteAllText(Path.Combine(vcDir, "Install-VCRedist.ps1"),
                VcRedistInstallScript(), new UTF8Encoding(false));

            AppendToSetupComplete(scriptsDir, "Visual C++ runtimes (silent install)", new[]
            {
                "powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0VCRedist\\Install-VCRedist.ps1\""
            });
            Log("Staged " + staged.Count + " Visual C++ runtime(s) to install silently at first boot.");
        }

        // First-boot script: installs every vc_redist*.exe staged under C:\WIB\Files\VCRedist, silently.
        // Exit codes: 0 installed, 3010 installed (reboot pending), 1638 a newer version already present.
        private static string VcRedistInstallScript()
        {
            return
@"$ErrorActionPreference = 'Continue'
$dir = 'C:\WIB\Files\VCRedist'
$log = 'C:\WIB\Logs\vcredist.log'
New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
function Write-Log([string]$m){ ('{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) | Tee-Object -FilePath $log -Append }
Write-Log '=== Visual C++ runtimes (first boot) ==='
if (-not (Test-Path $dir)) { Write-Log ('No VCRedist folder at ' + $dir + ' - nothing to do.'); exit 0 }
$installers = Get-ChildItem -Path $dir -Filter 'vc_redist*.exe' -File -ErrorAction SilentlyContinue | Sort-Object Name
if (-not $installers) { Write-Log 'No vc_redist*.exe found - nothing to do.'; exit 0 }
foreach ($exe in $installers) {
    Write-Log ('Installing: ' + $exe.Name)
    try {
        $proc = Start-Process -FilePath $exe.FullName -ArgumentList '/install','/quiet','/norestart' -Wait -PassThru
        switch ($proc.ExitCode) {
            0     { Write-Log ('  OK - installed (' + $exe.Name + ')') }
            3010  { Write-Log ('  OK - installed, reboot pending (' + $exe.Name + ')') }
            1638  { Write-Log ('  Skipped - newer version already present (' + $exe.Name + ')') }
            default { Write-Log ('  FAILED - exit ' + $proc.ExitCode + ' (' + $exe.Name + ')') }
        }
    } catch { Write-Log ('  ERROR - ' + $_.Exception.Message) }
}
Write-Log '=== done ==='
exit 0
";
        }

        // ---------------------------------------------------------------- Windows features (optional)
        // Enable optional Windows features in the mounted image. Currently .NET Framework 3.5 (NetFx3,
        // which also pulls in 2.0/3.0). Enabled offline from the ISO's sources\sxs payload so the
        // deployed PC doesn't have to fetch it from Windows Update on first use (which fails on offline
        // or locked-down machines). If no sxs payload is available (e.g. an offline WIM/ESD source),
        // the feature is skipped with a note rather than failing the build.
        private void ApplyFeatures(string mount, InjectionOptions o, CancellationToken ct)
        {
            var p = o != null ? o.Provision : null;
            if (p == null || !p.EnableNetFx3) return;

            string sxs = o != null ? o.SxsSource : null;
            if (string.IsNullOrWhiteSpace(sxs) || !Directory.Exists(sxs))
            {
                Log("  .NET 3.5: no sources\\sxs payload available (offline WIM/ESD source) - skipped. " +
                    "Use an ISO source to enable .NET 3.5 offline.");
                return;
            }

            Log("  Enabling .NET Framework 3.5 (offline, from sources\\sxs) ...");
            int rc = RunDism("/Image:\"" + mount + "\" /Enable-Feature /FeatureName:NetFx3 /All" +
                             " /Source:\"" + sxs + "\" /LimitAccess /LogPath:\"" + LastDismLog + "\"", ct);
            if (rc != 0)
                throw new Exception(".NET 3.5 enable failed (exit " + rc + "). Check that the ISO's " +
                                    "sources\\sxs payload matches the image build.");
            Log("  .NET Framework 3.5 enabled.");
        }

        // ---------------------------------------------------------------- provisioning (optional)
        // Applied to a mounted offline image: wallpaper, BGInfo, and unattend.xml in \Windows\Panther.
        private void ApplyProvisioning(string mount, InjectionOptions o)
        {
            var p = o != null ? o.Provision : null;
            if (p == null || !p.Enabled) return;

            try
            {
                if (!string.IsNullOrWhiteSpace(p.WallpaperPath) && File.Exists(p.WallpaperPath))
                    ApplyWallpaper(mount, p.WallpaperPath);
            }
            catch (Exception ex) { Log("Wallpaper provisioning skipped: " + ex.Message); }

            try
            {
                if (!string.IsNullOrWhiteSpace(p.BgInfoSourceDir) && Directory.Exists(p.BgInfoSourceDir))
                    ApplyBgInfo(mount, p.BgInfoSourceDir);
            }
            catch (Exception ex) { Log("BGInfo provisioning skipped: " + ex.Message); }

            try
            {
                ApplyWifi(mount, p);
            }
            catch (Exception ex) { Log("Wi-Fi provisioning skipped: " + ex.Message); }

            try
            {
                ApplyOffice(mount, p);
            }
            catch (Exception ex) { Log("Office/M365 provisioning skipped: " + ex.Message); }

            try
            {
                ApplyFilesAndScripts(mount, p);
            }
            catch (Exception ex) { Log("Files/Scripts provisioning skipped: " + ex.Message); }

            try
            {
                if (p.AnyUnattend)
                {
                    string panther = Path.Combine(mount, "Windows", "Panther");
                    Directory.CreateDirectory(panther);
                    File.WriteAllText(Path.Combine(panther, "unattend.xml"),
                        BuildUnattendXml(p), new UTF8Encoding(false));
                    Log("Wrote unattend.xml to \\Windows\\Panther.");
                }
            }
            catch (Exception ex) { Log("unattend.xml provisioning skipped: " + ex.Message); }
        }

        // Set the default wallpaper for new users by copying the image into the offline image
        // and pointing the Default-user hive's Control Panel\Desktop\Wallpaper at it.
        // Stage Wi-Fi profile(s) and/or a Wi-Fi config script, run once via SetupComplete.cmd.
        // SetupComplete.cmd runs as SYSTEM at the very end of Setup - after the injected drivers
        // (including the Wi-Fi adapter) are installed, which is exactly where the AX211-style
        // adapter script needs to run (never before sysprep/generalize).
        private void ApplyWifi(string mount, ProvisioningOptions p)
        {
            bool hasProfile = !string.IsNullOrWhiteSpace(p.WifiProfilePath) &&
                              (File.Exists(p.WifiProfilePath) || Directory.Exists(p.WifiProfilePath));
            bool hasScript = !string.IsNullOrWhiteSpace(p.WifiScriptPath) && File.Exists(p.WifiScriptPath);
            if (!hasProfile && !hasScript) return;

            string scriptsDir = Path.Combine(mount, "Windows", "Setup", "Scripts");
            Directory.CreateDirectory(scriptsDir);

            var lines = new List<string>();

            if (hasProfile)
            {
                string wifiDir = Path.Combine(scriptsDir, "WiFi");
                Directory.CreateDirectory(wifiDir);
                int n = 0;
                if (Directory.Exists(p.WifiProfilePath))
                {
                    foreach (string xml in Directory.GetFiles(p.WifiProfilePath, "*.xml"))
                    {
                        File.Copy(xml, Path.Combine(wifiDir, Path.GetFileName(xml)), true);
                        n++;
                    }
                }
                else
                {
                    File.Copy(p.WifiProfilePath, Path.Combine(wifiDir, Path.GetFileName(p.WifiProfilePath)), true);
                    n++;
                }
                // Import every staged profile for all users at first boot.
                lines.Add("for %%P in (\"%~dp0WiFi\\*.xml\") do netsh wlan add profile filename=\"%%~fP\" user=all");
                Log("Staged " + n + " Wi-Fi profile(s) for import at first boot.");
            }

            if (hasScript)
            {
                string scriptName = Path.GetFileName(p.WifiScriptPath);
                File.Copy(p.WifiScriptPath, Path.Combine(scriptsDir, scriptName), true);
                lines.Add("powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0" + scriptName + "\"");
                Log("Staged Wi-Fi configuration script (" + scriptName + ") to run after deployment.");
            }

            string cmd = Path.Combine(scriptsDir, "SetupComplete.cmd");
            var sb = new StringBuilder();
            if (File.Exists(cmd))
            {
                sb.Append(File.ReadAllText(cmd));
                if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
            }
            else
            {
                sb.AppendLine("@echo off");
            }
            sb.AppendLine("rem === Window Image Builder: Wi-Fi provisioning ===");
            foreach (string l in lines) sb.AppendLine(l);
            // No BOM - a BOM at the top of a .cmd breaks the first line.
            File.WriteAllText(cmd, sb.ToString(), new UTF8Encoding(false));
            Log("Wrote SetupComplete.cmd for Wi-Fi provisioning.");
        }

        // Stage a silent Microsoft 365 install that runs at first boot. We write a configuration.xml
        // (Display Level=None, language MatchOS) plus a first-boot PowerShell script that resolves and
        // downloads the Office Deployment Tool from Microsoft, then runs setup.exe /configure - which
        // pulls the M365 payload from the Office CDN and installs it silently. SetupComplete.cmd kicks
        // it off as SYSTEM, after the drivers (incl. networking) are installed.
        private void ApplyOffice(string mount, ProvisioningOptions p)
        {
            if (!p.OfficeInstall) return;

            string scriptsDir = Path.Combine(mount, "Windows", "Setup", "Scripts");
            string officeDir = Path.Combine(scriptsDir, "Office");
            Directory.CreateDirectory(officeDir);

            File.WriteAllText(Path.Combine(officeDir, "configuration.xml"),
                BuildOfficeConfigXml(p), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(officeDir, "Install-M365.ps1"),
                OfficeInstallScript(), new UTF8Encoding(false));

            AppendToSetupComplete(scriptsDir, "Microsoft 365 Apps (download + silent install)", new[]
            {
                "powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Office\\Install-M365.ps1\""
            });
            Log("Staged Microsoft 365 silent install (" + p.OfficeProductId + ", channel " +
                p.OfficeChannel + ", " + p.OfficeEdition + "-bit) to download and install at first boot.");
        }

        // Stage user-supplied first-boot payloads and scripts (Files / Scripts tab).
        //  - Files/folders are copied to C:\WIB\Files (they persist on the deployed PC and are reachable
        //    by scripts via the %WIB_FILES% environment variable).
        //  - .ps1 scripts are copied to C:\WIB\Scripts, numbered to lock their order, and invoked one
        //    after another from SetupComplete.cmd at first boot (each call blocks until the script exits,
        //    so they run as a daisy chain). Runs after the built-in provisioning (Wi-Fi, M365).
        private void ApplyFilesAndScripts(string mount, ProvisioningOptions p)
        {
            var files = new List<string>();
            if (p.BootFiles != null)
                foreach (string f in p.BootFiles)
                    if (!string.IsNullOrWhiteSpace(f) && (File.Exists(f) || Directory.Exists(f))) files.Add(f.Trim());

            var scripts = new List<string>();
            if (p.BootScripts != null)
                foreach (string s in p.BootScripts)
                    if (!string.IsNullOrWhiteSpace(s) && File.Exists(s)) scripts.Add(s.Trim());

            if (files.Count == 0 && scripts.Count == 0) return;

            // Cap at 10 each (UI enforces this too).
            if (files.Count > 10) files = files.GetRange(0, 10);
            if (scripts.Count > 10) scripts = scripts.GetRange(0, 10);

            string wibFiles   = Path.Combine(mount, "WIB", "Files");
            string wibScripts = Path.Combine(mount, "WIB", "Scripts");

            // --- Stage files / folders -> C:\WIB\Files ---
            if (files.Count > 0)
            {
                Directory.CreateDirectory(wibFiles);
                int nf = 0, nd = 0;
                foreach (string entry in files)
                {
                    if (Directory.Exists(entry))
                    {
                        string name = new DirectoryInfo(entry.TrimEnd('\\', '/')).Name;
                        if (string.IsNullOrEmpty(name)) name = "folder";
                        CopyDirectory(entry, Path.Combine(wibFiles, name));
                        nd++;
                    }
                    else
                    {
                        File.Copy(entry, Path.Combine(wibFiles, Path.GetFileName(entry)), true);
                        nf++;
                    }
                }
                Log("Staged " + nf + " file(s) and " + nd + " folder(s) to C:\\WIB\\Files (scripts reach them via %WIB_FILES%).");
            }

            // --- Stage scripts -> C:\WIB\Scripts, numbered to preserve run order ---
            var cmds = new List<string>();
            if (scripts.Count > 0)
            {
                Directory.CreateDirectory(wibScripts);
                cmds.Add("set \"WIB_HOME=C:\\WIB\"");
                cmds.Add("set \"WIB_FILES=C:\\WIB\\Files\"");
                for (int i = 0; i < scripts.Count; i++)
                {
                    string staged = (i + 1).ToString("00") + "-" + Path.GetFileName(scripts[i]);
                    File.Copy(scripts[i], Path.Combine(wibScripts, staged), true);
                    cmds.Add("echo [WIB] Running first-boot script " + staged);
                    // A synchronous call: the next script only starts once this one exits (daisy chain).
                    cmds.Add("powershell -NoProfile -ExecutionPolicy Bypass -File \"C:\\WIB\\Scripts\\" + staged + "\"");
                }
                Log("Staged " + scripts.Count + " first-boot script(s) to run in order (daisy-chained) at first boot.");
            }
            else
            {
                // Files but no scripts - still note where they landed.
                Log("No first-boot scripts supplied; files remain available at C:\\WIB\\Files.");
            }

            if (cmds.Count > 0)
            {
                string scriptsDir = Path.Combine(mount, "Windows", "Setup", "Scripts");
                Directory.CreateDirectory(scriptsDir);
                AppendToSetupComplete(scriptsDir, "Custom first-boot files & scripts", cmds);
                Log("Wrote first-boot script chain to SetupComplete.cmd.");
            }
        }

        // Recursively copy a directory tree (used to stage first-boot payload folders).
        private static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src))
                File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), true);
            foreach (string dir in Directory.GetDirectories(src))
                CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
        }

        // Silent ODT configuration: installs from the Office CDN, no UI, language follows the image.
        private static string BuildOfficeConfigXml(ProvisioningOptions p)
        {
            string edition = p.OfficeEdition == "32" ? "32" : "64";
            string channel = string.IsNullOrWhiteSpace(p.OfficeChannel) ? "Current" : p.OfficeChannel;
            string product = string.IsNullOrWhiteSpace(p.OfficeProductId) ? "O365ProPlusRetail" : p.OfficeProductId;

            var sb = new StringBuilder();
            sb.AppendLine("<Configuration>");
            sb.AppendLine("  <Add OfficeClientEdition=\"" + edition + "\" Channel=\"" + channel + "\">");
            sb.AppendLine("    <Product ID=\"" + product + "\">");
            sb.AppendLine("      <Language ID=\"MatchOS\" />");
            sb.AppendLine("    </Product>");
            sb.AppendLine("  </Add>");
            sb.AppendLine("  <Property Name=\"FORCEAPPSHUTDOWN\" Value=\"TRUE\" />");
            sb.AppendLine("  <Display Level=\"None\" AcceptEULA=\"TRUE\" />");
            sb.AppendLine("</Configuration>");
            return sb.ToString();
        }

        // First-boot installer. Resolves the current Office Deployment Tool link from the Microsoft
        // Download Center (the direct link rotates per build), downloads + extracts it, then runs
        // setup.exe /configure against the staged configuration.xml. Logs to %TEMP%\WIB-M365.log.
        private static string OfficeInstallScript()
        {
            return
@"$ErrorActionPreference = 'Stop'
$log = Join-Path $env:TEMP 'WIB-M365.log'
function Write-L($m){ ('{0}  {1}' -f (Get-Date -Format s), $m) | Tee-Object -FilePath $log -Append | Out-Null }
try {
  [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
  $work = Join-Path $env:TEMP 'WIB-M365'
  New-Item -ItemType Directory -Force -Path $work | Out-Null
  $odt = $null
  foreach ($u in @('https://www.microsoft.com/en-us/download/details.aspx?id=49117','https://www.microsoft.com/en-us/download/confirmation.aspx?id=49117')) {
    try {
      $html = (Invoke-WebRequest -UseBasicParsing -Uri $u).Content
      $hit = [regex]::Matches($html, 'https://download\.microsoft\.com/download/\S+?\.exe') |
             ForEach-Object { $_.Value } |
             Where-Object { $_ -match 'officedeploymenttool' } |
             Select-Object -First 1
      if ($hit) { $odt = $hit; break }
    } catch { Write-L ('lookup failed: ' + $_.Exception.Message) }
  }
  if (-not $odt) { throw 'Could not resolve the Office Deployment Tool download link.' }
  Write-L ('ODT: ' + $odt)
  $exe = Join-Path $work 'odt.exe'
  Invoke-WebRequest -UseBasicParsing -Uri $odt -OutFile $exe
  Start-Process -FilePath $exe -ArgumentList @('/quiet', ('/extract:' + $work)) -Wait
  $setup = Join-Path $work 'setup.exe'
  if (-not (Test-Path $setup)) { throw 'setup.exe not found after extracting the ODT.' }
  Write-L 'Downloading and installing Microsoft 365 Apps (silent)...'
  $cfg = Join-Path $PSScriptRoot 'configuration.xml'
  $proc = Start-Process -FilePath $setup -ArgumentList @('/configure', $cfg) -Wait -PassThru
  Write-L ('setup.exe exit code: ' + $proc.ExitCode)
} catch {
  Write-L ('ERROR: ' + $_.Exception.Message)
}
";
        }

        // Append a labelled block of commands to SetupComplete.cmd (created if missing, no BOM -
        // a BOM at the top of a .cmd breaks the first line).
        private void AppendToSetupComplete(string scriptsDir, string label, IEnumerable<string> lines)
        {
            string cmd = Path.Combine(scriptsDir, "SetupComplete.cmd");
            var sb = new StringBuilder();
            if (File.Exists(cmd))
            {
                sb.Append(File.ReadAllText(cmd));
                if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
            }
            else
            {
                sb.AppendLine("@echo off");
            }
            sb.AppendLine("rem === Window Image Builder: " + label + " ===");
            foreach (string l in lines) sb.AppendLine(l);
            File.WriteAllText(cmd, sb.ToString(), new UTF8Encoding(false));
        }

        private void ApplyWallpaper(string mount, string src)
        {
            string ext = Path.GetExtension(src);
            if (string.IsNullOrEmpty(ext)) ext = ".jpg";
            bool isJpg = ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                         ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);

            // Keep a reference copy under DemoLab.
            string destDir = Path.Combine(mount, "Windows", "Web", "Wallpaper", "DemoLab");
            Directory.CreateDirectory(destDir);
            File.Copy(src, Path.Combine(destDir, "wallpaper" + ext), true);
            string onTarget = "C:\\Windows\\Web\\Wallpaper\\DemoLab\\wallpaper" + ext;

            // Become the OS DEFAULT theme wallpaper by overwriting img0.jpg (+ the 4K/DPI variants).
            // This is the only offline method that DISPLAYS before Windows is activated: the default
            // wallpaper always renders (only user-INITIATED changes are gated by activation), and it
            // stays fully changeable - it is a default, not a PersonalizationCSP lock. Needs a JPG
            // source because the target filename must remain img0.jpg.
            if (isJpg)
            {
                OverwriteImageFile(Path.Combine(mount, "Windows", "Web", "Wallpaper", "Windows", "img0.jpg"), src);
                string dir4k = Path.Combine(mount, "Windows", "Web", "4K", "Wallpaper", "Windows");
                if (Directory.Exists(dir4k))
                    foreach (string v in Directory.GetFiles(dir4k, "img0_*.jpg"))
                        OverwriteImageFile(v, src);
                onTarget = "C:\\Windows\\Web\\Wallpaper\\Windows\\img0.jpg";
            }
            else
            {
                Log("Wallpaper is not a JPG - skipped default-theme replacement; it will display only after Windows is activated.");
            }

            // Default-user hive: inherited by every newly created profile, points at the same image,
            // and stays changeable. WallpaperStyle 10 = Fill, TileWallpaper 0 = no tile.
            string hive = Path.Combine(mount, "Users", "Default", "NTUSER.DAT");
            if (File.Exists(hive))
            {
                const string key = "HKLM\\DDI_DEF";
                RunProcess("reg.exe", "load " + key + " \"" + hive + "\"", false, CancellationToken.None);
                try
                {
                    RunProcess("reg.exe", "add \"" + key + "\\Control Panel\\Desktop\" /v Wallpaper /t REG_SZ /d \"" + onTarget + "\" /f", false, CancellationToken.None);
                    RunProcess("reg.exe", "add \"" + key + "\\Control Panel\\Desktop\" /v WallpaperStyle /t REG_SZ /d 10 /f", false, CancellationToken.None);
                    RunProcess("reg.exe", "add \"" + key + "\\Control Panel\\Desktop\" /v TileWallpaper /t REG_SZ /d 0 /f", false, CancellationToken.None);

                    // Windows 11 sets the desktop background to Windows Spotlight (rotating Bing photos)
                    // by default, which OVERRIDES any static wallpaper - that is why the image never showed.
                    // Turn off the desktop Spotlight collection so the static picture (img0.jpg) renders.
                    // Per-user policy value: no lock, no "managed by your organization" banner.
                    RunProcess("reg.exe", "add \"" + key + "\\Software\\Policies\\Microsoft\\Windows\\CloudContent\" /v DisableSpotlightCollectionOnDesktop /t REG_DWORD /d 1 /f", false, CancellationToken.None);
                }
                finally { UnloadHive(key); }
            }

            Log("Default wallpaper set (" + Path.GetFileName(src) + ") - OS default theme image, Spotlight disabled, changeable, displays pre-activation.");
        }

        // Overwrite a TrustedInstaller-owned file inside the mounted image (take ownership first).
        // Tolerant: a single failed file is logged and skipped, never aborts the build.
        private void OverwriteImageFile(string mountedPath, string src)
        {
            if (!File.Exists(mountedPath)) return;
            try
            {
                RunProcess("takeown.exe", "/f \"" + mountedPath + "\"", false, CancellationToken.None);
                RunProcess("icacls.exe", "\"" + mountedPath + "\" /grant *S-1-5-32-544:F", false, CancellationToken.None);
                File.SetAttributes(mountedPath, FileAttributes.Normal);
                File.Copy(src, mountedPath, true);
            }
            catch (Exception ex) { Log("Could not replace " + Path.GetFileName(mountedPath) + ": " + ex.Message); }
        }

        // Unload an offline hive; lingering handles need a GC + retry or the commit fails.
        private void UnloadHive(string key)
        {
            for (int i = 0; i < 4; i++)
            {
                if (RunProcess("reg.exe", "unload " + key, false, CancellationToken.None) == 0) return;
                GC.Collect(); GC.WaitForPendingFinalizers();
                System.Threading.Thread.Sleep(600);
            }
        }

        // Copy the BGInfo payload into C:\BGInfo and add a per-logon launcher to the common Startup folder.
        private void ApplyBgInfo(string mount, string srcDir)
        {
            string dest = Path.Combine(mount, "BGInfo");
            Directory.CreateDirectory(dest);
            foreach (var f in Directory.EnumerateFiles(srcDir))
                File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);

            string runBat = Directory.EnumerateFiles(dest, "*.bat")
                .FirstOrDefault(x => Path.GetFileName(x).ToLowerInvariant().Contains("bginfo"))
                ?? Directory.EnumerateFiles(dest, "*.bat").FirstOrDefault();
            string exe = Directory.EnumerateFiles(dest, "*.exe")
                .FirstOrDefault(x => Path.GetFileName(x).ToLowerInvariant().Contains("bginfo"))
                ?? Directory.EnumerateFiles(dest, "*.exe").FirstOrDefault();
            string bgi = Directory.EnumerateFiles(dest, "*.bgi").FirstOrDefault();

            string cmd;
            if (exe != null)
                cmd = "@echo off\r\nstart \"\" \"C:\\BGInfo\\" + Path.GetFileName(exe) + "\"" +
                      (bgi != null ? " \"C:\\BGInfo\\" + Path.GetFileName(bgi) + "\"" : "") +
                      " /timer:0 /silent /nolicprompt\r\n";
            else if (runBat != null)
                cmd = "@echo off\r\ncd /d C:\\BGInfo\r\ncall \"" + Path.GetFileName(runBat) + "\"\r\n";
            else
            {
                Log("BGInfo: no .exe/.bat in source; files copied to C:\\BGInfo, no launcher added.");
                return;
            }

            string startup = Path.Combine(mount, "ProgramData", "Microsoft", "Windows",
                "Start Menu", "Programs", "StartUp");
            Directory.CreateDirectory(startup);
            File.WriteAllText(Path.Combine(startup, "BGInfo.cmd"), cmd);
            Log("BGInfo deployed to C:\\BGInfo (runs at logon" + (bgi != null ? " with " + Path.GetFileName(bgi) : "") + ").");
        }

        private static string XmlEsc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // Build an autounattend/unattend.xml for the requested partition layout / account / OOBE / regional.
        // forIso=true (ISO root) also emits a windowsPE pass with the disk layout when a non-default
        // partition preset is selected; the offline-WIM unattend.xml never needs it.
        private string BuildUnattendXml(ProvisioningOptions p, bool forIso = false)
        {
            const string attr = "processorArchitecture=\"amd64\" publicKeyToken=\"31bf3856ad364e35\" " +
                "language=\"neutral\" versionScope=\"nonSxS\" " +
                "xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\" " +
                "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            sb.Append("<unattend xmlns=\"urn:schemas-microsoft-com:unattend\">\r\n");

            // windowsPE pass: full disk layout + unattended image apply (ISO clean install only).
            bool partition = forIso && !string.IsNullOrEmpty(p.PartitionLayout) &&
                             !string.Equals(p.PartitionLayout, "default", StringComparison.OrdinalIgnoreCase);
            if (partition) AppendPartitionPass(sb, p, attr);

            // specialize pass: apply the product key to the installed OS (optional). Works for both ISO
            // and offline-WIM targets, independent of the partition layout.
            if (!string.IsNullOrWhiteSpace(p.ProductKey))
            {
                sb.Append("  <settings pass=\"specialize\">\r\n");
                sb.Append("    <component name=\"Microsoft-Windows-Shell-Setup\" " + attr + ">\r\n");
                sb.Append("      <ProductKey>" + XmlEsc(p.ProductKey.Trim()) + "</ProductKey>\r\n");
                sb.Append("    </component>\r\n");
                sb.Append("  </settings>\r\n");
            }

            // oobeSystem pass: regional, OOBE bypass, local admin - only if any of those were requested.
            if (p.AnyUnattend)
            {
            sb.Append("  <settings pass=\"oobeSystem\">\r\n");

            bool hasIntl = !string.IsNullOrWhiteSpace(p.Locale) || !string.IsNullOrWhiteSpace(p.Keyboard);
            if (hasIntl)
            {
                string loc = XmlEsc(string.IsNullOrWhiteSpace(p.Locale) ? "en-US" : p.Locale.Trim());
                string kbd = XmlEsc(string.IsNullOrWhiteSpace(p.Keyboard) ? loc : p.Keyboard.Trim());
                sb.Append("    <component name=\"Microsoft-Windows-International-Core\" " + attr + ">\r\n");
                sb.Append("      <InputLocale>" + kbd + "</InputLocale>\r\n");
                sb.Append("      <SystemLocale>" + loc + "</SystemLocale>\r\n");
                sb.Append("      <UILanguage>en-US</UILanguage>\r\n");
                sb.Append("      <UserLocale>" + loc + "</UserLocale>\r\n");
                sb.Append("    </component>\r\n");
            }

            sb.Append("    <component name=\"Microsoft-Windows-Shell-Setup\" " + attr + ">\r\n");
            if (p.BypassOobe)
            {
                sb.Append("      <OOBE>\r\n");
                sb.Append("        <HideEULAPage>true</HideEULAPage>\r\n");
                sb.Append("        <HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>\r\n");
                sb.Append("        <HideOnlineAccountScreens>true</HideOnlineAccountScreens>\r\n");
                sb.Append("        <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>\r\n");
                sb.Append("        <NetworkLocation>Work</NetworkLocation>\r\n");
                sb.Append("        <ProtectYourPC>3</ProtectYourPC>\r\n");
                sb.Append("        <SkipUserOOBE>true</SkipUserOOBE>\r\n");
                sb.Append("        <SkipMachineOOBE>true</SkipMachineOOBE>\r\n");
                sb.Append("      </OOBE>\r\n");
            }
            if (p.CreateAdmin && !string.IsNullOrWhiteSpace(p.AdminUser))
            {
                string user = XmlEsc(p.AdminUser.Trim());
                sb.Append("      <UserAccounts>\r\n        <LocalAccounts>\r\n");
                sb.Append("          <LocalAccount wcm:action=\"add\">\r\n");
                sb.Append("            <Name>" + user + "</Name>\r\n");
                sb.Append("            <DisplayName>" + user + "</DisplayName>\r\n");
                sb.Append("            <Group>Administrators</Group>\r\n");
                sb.Append("            <Password><Value></Value><PlainText>true</PlainText></Password>\r\n");
                sb.Append("          </LocalAccount>\r\n");
                sb.Append("        </LocalAccounts>\r\n      </UserAccounts>\r\n");

                if (p.AutoLogon)
                {
                    sb.Append("      <AutoLogon>\r\n");
                    sb.Append("        <Enabled>true</Enabled>\r\n");
                    sb.Append("        <Username>" + user + "</Username>\r\n");
                    sb.Append("        <LogonCount>999</LogonCount>\r\n");
                    sb.Append("        <Password><Value></Value><PlainText>true</PlainText></Password>\r\n");
                    sb.Append("      </AutoLogon>\r\n");
                }
            }
            sb.Append("    </component>\r\n");
            sb.Append("  </settings>\r\n");
            }
            sb.Append("</unattend>\r\n");
            return sb.ToString();
        }

        // Emit a windowsPE settings pass that wipes disk 0 and lays down a UEFI/GPT layout with a
        // recovery (WINRETOOLS) partition, then installs the image unattended. The recovery partition is
        // placed first so the OS partition can Extend to fill the disk in a static answer file (the
        // Microsoft-documented pattern). "dell" = 1500 MB ESP + 128 MB MSR; "standard" = 500 MB ESP + 16 MB MSR.
        private void AppendPartitionPass(StringBuilder sb, ProvisioningOptions p, string attr)
        {
            bool big = string.Equals(p.PartitionLayout, "oem", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(p.PartitionLayout, "dell", StringComparison.OrdinalIgnoreCase); // legacy tag
            int esp = big ? 1500 : 500;
            int msr = big ? 128 : 16;
            int rec = 1000;
            const string recGuid = "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC";

            sb.Append("  <settings pass=\"windowsPE\">\r\n");
            sb.Append("    <component name=\"Microsoft-Windows-Setup\" " + attr + ">\r\n");
            sb.Append("      <DiskConfiguration>\r\n");
            sb.Append("        <WillShowUI>OnError</WillShowUI>\r\n");
            sb.Append("        <Disk wcm:action=\"add\">\r\n");
            sb.Append("          <DiskID>0</DiskID>\r\n");
            sb.Append("          <WillWipeDisk>true</WillWipeDisk>\r\n");
            sb.Append("          <CreatePartitions>\r\n");
            sb.Append("            <CreatePartition wcm:action=\"add\"><Order>1</Order><Type>Primary</Type><Size>" + rec + "</Size></CreatePartition>\r\n");
            sb.Append("            <CreatePartition wcm:action=\"add\"><Order>2</Order><Type>EFI</Type><Size>" + esp + "</Size></CreatePartition>\r\n");
            sb.Append("            <CreatePartition wcm:action=\"add\"><Order>3</Order><Type>MSR</Type><Size>" + msr + "</Size></CreatePartition>\r\n");
            sb.Append("            <CreatePartition wcm:action=\"add\"><Order>4</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>\r\n");
            sb.Append("          </CreatePartitions>\r\n");
            sb.Append("          <ModifyPartitions>\r\n");
            sb.Append("            <ModifyPartition wcm:action=\"add\"><Order>1</Order><PartitionID>1</PartitionID><Label>WINRETOOLS</Label><Format>NTFS</Format><TypeID>" + recGuid + "</TypeID></ModifyPartition>\r\n");
            sb.Append("            <ModifyPartition wcm:action=\"add\"><Order>2</Order><PartitionID>2</PartitionID><Label>ESP</Label><Format>FAT32</Format></ModifyPartition>\r\n");
            sb.Append("            <ModifyPartition wcm:action=\"add\"><Order>3</Order><PartitionID>3</PartitionID></ModifyPartition>\r\n");
            sb.Append("            <ModifyPartition wcm:action=\"add\"><Order>4</Order><PartitionID>4</PartitionID><Label>OS</Label><Letter>C</Letter><Format>NTFS</Format></ModifyPartition>\r\n");
            sb.Append("          </ModifyPartitions>\r\n");
            sb.Append("        </Disk>\r\n");
            sb.Append("      </DiskConfiguration>\r\n");
            sb.Append("      <ImageInstall>\r\n");
            sb.Append("        <OSImage>\r\n");
            sb.Append("          <InstallTo><DiskID>0</DiskID><PartitionID>4</PartitionID></InstallTo>\r\n");
            sb.Append("          <WillShowUI>OnError</WillShowUI>\r\n");
            sb.Append("        </OSImage>\r\n");
            sb.Append("      </ImageInstall>\r\n");
            sb.Append("      <UserData>\r\n");
            sb.Append("        <AcceptEula>true</AcceptEula>\r\n");
            sb.Append("      </UserData>\r\n");
            sb.Append("    </component>\r\n");
            sb.Append("  </settings>\r\n");
        }

        // ---------------------------------------------------------------- service an ISO end-to-end
        private void ServiceIsoCore(InjectionOptions o, List<string> folders, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(o.ImagePath) || !File.Exists(o.ImagePath))
                throw new FileNotFoundException("ISO not found: " + o.ImagePath);
            if (o.Editions == null || o.Editions.Count == 0) throw new Exception("No editions selected.");

            string oscdimg = ImageTools.FindOscdimg();
            if (oscdimg == null)
                throw new Exception("oscdimg.exe not found. Install the Windows ADK 'Deployment Tools' " +
                    "(or add oscdimg.exe to PATH) to build a bootable ISO.");
            Log("Using oscdimg: " + oscdimg);

            string work = Path.Combine(o.CacheRoot, "iso-staging-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            string staging = Path.Combine(work, "contents");
            Directory.CreateDirectory(staging);

            string letter = null;
            try
            {
                Log("Mounting ISO ...");
                Prog(-1);
                letter = ImageTools.MountIso(o.ImagePath);
                Log("Mounted at " + letter + ":  copying contents to staging ...");
                // Source is a drive root: must NOT be quoted with a trailing backslash
                // ("E:\" makes the \ escape the quote). Drive roots have no spaces, so leave unquoted.
                // /COPY:DT (data+timestamps, NOT attributes) so files copied off the
                // read-only ISO don't inherit the read-only flag and block the swap below.
                int rc = RunProcess("robocopy.exe",
                    letter + ":\\ \"" + staging + "\" /E /COPY:DT /NFL /NDL /NJH /NJS /R:1 /W:1 /XJ", false, ct);
                if (rc >= 8) throw new Exception("robocopy failed (exit " + rc + ").");
            }
            finally
            {
                if (letter != null) { Log("Dismounting ISO ..."); try { ImageTools.DismountIso(o.ImagePath); } catch { } }
            }

            string srcWim = Path.Combine(staging, "sources", "install.wim");
            string srcEsd = Path.Combine(staging, "sources", "install.esd");
            string source = File.Exists(srcWim) ? srcWim : (File.Exists(srcEsd) ? srcEsd : null);
            if (source == null) throw new Exception("ISO has no sources\\install.wim or install.esd.");

            // Export the selected editions into a fresh install.wim.
            string newWim = Path.Combine(staging, "sources", "install_new.wim");
            if (File.Exists(newWim)) File.Delete(newWim);
            Log("Exporting " + o.Editions.Count + " selected edition(s) into a fresh install.wim ...");
            foreach (var ed in o.Editions)
            {
                Log("  Export index " + ed.Index + " (" + ed.Name + ")");
                int rc = RunDism("/Export-Image /SourceImageFile:\"" + source + "\" /SourceIndex:" + ed.Index +
                                 " /DestinationImageFile:\"" + newWim + "\" /Compress:max", ct);
                if (rc != 0) throw new Exception("Export-Image index " + ed.Index + " failed (exit " + rc + ").");
            }

            // ISO content is read-only; clear the attribute so we can replace install.wim/esd.
            ClearReadOnly(srcWim);
            ClearReadOnly(srcEsd);
            string finalWim = Path.Combine(staging, "sources", "install.wim");
            if (File.Exists(srcWim)) File.Delete(srcWim);
            if (File.Exists(srcEsd)) File.Delete(srcEsd);
            if (File.Exists(finalWim)) { ClearReadOnly(finalWim); File.Delete(finalWim); }
            File.Move(newWim, finalWim);

            var newEditions = ImageTools.GetWimEditions(finalWim);
            Log("New install.wim contains " + newEditions.Count + " edition(s); servicing each ...");
            // The .NET 3.5 payload lives in the ISO's sources\sxs - hand it to the feature-enable step.
            o.SxsSource = Path.Combine(staging, "sources", "sxs");
            ServiceWimCore(finalWim, newEditions, folders, o.CacheRoot, o, ct);

            // Optionally inject the storage drivers into the boot/Setup image so RAID/VMD machines
            // can see the disk during Setup (no manual "Load Driver" needed).
            if (o.Provision != null && o.Provision.ServiceBootImage)
            {
                try { ServiceBootWim(Path.Combine(staging, "sources", "boot.wim"), folders, o.CacheRoot, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log("Boot image servicing skipped: " + ex.Message); }
            }

            // autounattend.xml at the ISO root drives the clean install (partition layout, account, OOBE, locale).
            bool wantPartition = o.Provision != null && o.Provision.Enabled &&
                                 !string.IsNullOrEmpty(o.Provision.PartitionLayout) &&
                                 !string.Equals(o.Provision.PartitionLayout, "default", StringComparison.OrdinalIgnoreCase);
            if (o.Provision != null && o.Provision.Enabled && (o.Provision.AnyUnattend || wantPartition))
            {
                string uaPath = Path.Combine(staging, "autounattend.xml");
                ClearReadOnly(uaPath);   // a reused ISO can carry a read-only autounattend.xml that blocks the write
                File.WriteAllText(uaPath,
                    BuildUnattendXml(o.Provision, true), new UTF8Encoding(false));
                Log("Wrote autounattend.xml to ISO root" + (wantPartition ? " (with partition layout: " + o.Provision.PartitionLayout + ")." : "."));
            }

            // Rebuild a bootable ISO.
            if (string.IsNullOrEmpty(o.OutputIso))
                o.OutputIso = Path.Combine(Path.GetDirectoryName(o.ImagePath) ?? ".",
                    Path.GetFileNameWithoutExtension(o.ImagePath) + "_drivers.iso");

            Log("Building bootable ISO -> " + o.OutputIso);
            Prog(-1);
            BuildIso(oscdimg, staging, o.OutputIso, ct);
            Log("ISO created: " + o.OutputIso);
            Log("Write it to USB with Rufus to make bootable media.");

            try { Directory.Delete(work, true); } catch { }
        }

        // Inject the storage-controller drivers into boot.wim (index 1 = WinPE, index 2 = Setup) so that
        // WinPE/Setup can see the disk on machines with Intel RST/VMD RAID enabled. We inject only the
        // storage-class INFs (SCSIAdapter / HDC) to keep boot.wim lean; if none are detected we fall back
        // to the full set. Failures per-index are non-fatal.
        private void ServiceBootWim(string bootWim, List<string> folders, string cacheRoot, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(bootWim) || !File.Exists(bootWim))
            {
                Log("Boot image servicing skipped: boot.wim not found at " + bootWim + ".");
                return;
            }

            if (ImageTools.FindWinPE() == null)
                Log("Boot image: WARNING - Windows PE add-on for the ADK not detected. boot.wim driver " +
                    "injection may fail; if it does, install the WinPE add-on (Settings > Prerequisites). Attempting anyway.");

            var storageInfs = FindStorageInfs(folders);
            bool useAll = storageInfs.Count == 0;
            if (useAll)
                Log("Boot image: no storage-class INF detected; injecting all selected drivers (boot.wim will be larger).");
            else
                Log("Boot image: " + storageInfs.Count + " storage driver INF(s) to inject into WinPE + Setup.");

            foreach (int idx in new[] { 1, 2 })
            {
                ct.ThrowIfCancellationRequested();
                string mnt = Path.Combine(cacheRoot, "bootwim-mnt-" + idx);
                try { if (Directory.Exists(mnt)) ForceDeleteDir(mnt); } catch { }
                Directory.CreateDirectory(mnt);

                Log("Servicing boot.wim index " + idx + " (" + (idx == 1 ? "WinPE" : "Setup") + ") ...");
                int rc = RunDism("/Mount-Image /ImageFile:\"" + bootWim + "\" /Index:" + idx + " /MountDir:\"" + mnt + "\"", ct);
                if (rc != 0)
                {
                    Log("  boot.wim index " + idx + " mount failed (exit " + rc + ") - skipping.");
                    try { Directory.Delete(mnt, true); } catch { }
                    continue;
                }

                bool committed = false;
                try
                {
                    int added = 0;
                    if (useAll)
                    {
                        foreach (var f in folders)
                            if (RunDism("/Image:\"" + mnt + "\" /Add-Driver /Driver:\"" + f + "\" /Recurse", ct) == 0) added++;
                    }
                    else
                    {
                        foreach (var inf in storageInfs)
                            if (RunDism("/Image:\"" + mnt + "\" /Add-Driver /Driver:\"" + inf + "\"", ct) == 0) added++;
                    }
                    Log("  added drivers to boot.wim index " + idx + ".");

                    int urc = RunDism("/Unmount-Image /MountDir:\"" + mnt + "\" /Commit", ct);
                    committed = urc == 0;
                    if (!committed) Log("  boot.wim index " + idx + " commit failed (exit " + urc + ").");
                }
                finally
                {
                    if (!committed)
                        RunDism("/Unmount-Image /MountDir:\"" + mnt + "\" /Discard", CancellationToken.None);
                    try { Directory.Delete(mnt, true); } catch { }
                }
            }
            Log("Boot image servicing complete - RAID/VMD machines should see the disk in Setup.");
        }

        // Find storage-controller INFs (SCSIAdapter / HDC) among the extracted driver folders.
        private List<string> FindStorageInfs(List<string> folders)
        {
            var result = new List<string>();
            if (folders == null) return result;
            foreach (var folder in folders)
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                string[] infs;
                try { infs = Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories); }
                catch { continue; }
                foreach (var inf in infs)
                {
                    try
                    {
                        string cls = ReadInfClass(inf);
                        if (cls.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) ||
                            cls.Equals("HDC", StringComparison.OrdinalIgnoreCase))
                            result.Add(inf);
                    }
                    catch { }
                }
            }
            return result;
        }

        // Read the Class= value from an INF's [Version] section (not ClassGuid).
        private static string ReadInfClass(string infPath)
        {
            try
            {
                foreach (var raw in File.ReadLines(infPath))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (key.Equals("Class", StringComparison.OrdinalIgnoreCase))
                        return line.Substring(eq + 1).Trim().Trim('"', ';').Trim();
                }
            }
            catch { }
            return "";
        }

        private void BuildIso(string oscdimg, string staging, string outIso, CancellationToken ct)
        {
            string etfs = Path.Combine(staging, "boot", "etfsboot.com");
            string efisys = Path.Combine(staging, "efi", "microsoft", "boot", "efisys.bin");

            string bootdata;
            if (File.Exists(etfs) && File.Exists(efisys))
                bootdata = "-bootdata:2#p0,e,b" + etfs + "#pEF,e,b" + efisys;
            else if (File.Exists(efisys))
                bootdata = "-bootdata:1#pEF,e,b" + efisys;
            else
            {
                Log("WARNING: boot files not found in staging; the ISO may not be bootable.");
                bootdata = "";
            }

            string outDir = Path.GetDirectoryName(outIso);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            if (File.Exists(outIso)) { try { File.Delete(outIso); } catch { } }

            string args = "-m -o -u2 -udfver102 " + bootdata + " \"" + staging + "\" \"" + outIso + "\"";
            int rc = RunProcess(oscdimg, args, true, ct);
            if (rc != 0)
                throw new Exception("oscdimg failed (exit " + rc + "). Is the Windows ADK 'Deployment Tools' installed?");
        }

        // ---------------------------------------------------------------- process helpers
        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    var a = File.GetAttributes(path);
                    if ((a & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                        File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
                }
            }
            catch { }
        }

        // Stop the Content Delivery Manager from silently installing promoted Store apps (WhatsApp,
        // Spotify, Instagram, TikTok, etc.) on first internet connection. The reliable lever on Pro is the
        // per-user ContentDeliveryManager keys, seeded into the default-user hive so every new profile
        // inherits them; the CloudContent machine policy is added too (honored on Enterprise/Education).
        private void SeedConsumerBlock(string mount)
        {
            Log("Debloat: disabling consumer app auto-install (Content Delivery Manager) ...");

            // Per-user: default-user hive -> inherited by every newly created profile.
            string hive = Path.Combine(mount, "Users", "Default", "NTUSER.DAT");
            if (File.Exists(hive))
            {
                const string key = "HKLM\\DDI_CDM";
                RunProcess("reg.exe", "load " + key + " \"" + hive + "\"", false, CancellationToken.None);
                try
                {
                    string cdm = key + "\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager";
                    string[] vals =
                    {
                        "SilentInstalledAppsEnabled", "PreInstalledAppsEnabled", "PreInstalledAppsEverEnabled",
                        "OemPreInstalledAppsEnabled", "ContentDeliveryAllowed",
                        "SubscribedContent-338387Enabled", "SubscribedContent-338388Enabled",
                        "SubscribedContent-338389Enabled", "SubscribedContent-310093Enabled",
                        "SubscribedContent-353698Enabled"
                    };
                    foreach (var v in vals)
                        RunProcess("reg.exe", "add \"" + cdm + "\" /v " + v + " /t REG_DWORD /d 0 /f", false, CancellationToken.None);
                }
                finally { UnloadHive(key); }
            }
            else Log("  default-user hive not found - skipped per-user keys.");

            // Machine-wide policy: honored on Enterprise/Education, harmless on Pro.
            string soft = Path.Combine(mount, "Windows", "System32", "config", "SOFTWARE");
            if (File.Exists(soft))
            {
                const string key = "HKLM\\DDI_SW";
                RunProcess("reg.exe", "load " + key + " \"" + soft + "\"", false, CancellationToken.None);
                try
                {
                    string cc = key + "\\Policies\\Microsoft\\Windows\\CloudContent";
                    RunProcess("reg.exe", "add \"" + cc + "\" /v DisableWindowsConsumerFeatures /t REG_DWORD /d 1 /f", false, CancellationToken.None);
                    RunProcess("reg.exe", "add \"" + cc + "\" /v DisableConsumerAccountStateContent /t REG_DWORD /d 1 /f", false, CancellationToken.None);
                }
                finally { UnloadHive(key); }
            }

            Log("Debloat: consumer app auto-install disabled (default-user CDM keys + CloudContent policy).");
        }

        private void ApplyDebloat(string mount, InjectionOptions o)
        {
            var d = o != null ? o.Debloat : null;
            if (d == null) return;

            if (d.BlockConsumerApps) SeedConsumerBlock(mount);

            if (!d.Enabled || d.RemovePrefixes == null || d.RemovePrefixes.Count == 0) return;

            Log("Debloat: scanning provisioned appx packages ...");
            string list = RunDismCapture("/English /Image:\"" + mount + "\" /Get-ProvisionedAppxPackages");

            // Each provisioned entry has a DisplayName line and a PackageName line.
            var pkgs = new List<string[]>(); // [displayName, packageName]
            string curDisplay = null;
            foreach (var raw in list.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                int c = line.IndexOf(':');
                if (c < 0) continue;
                string key = line.Substring(0, c).Trim();
                string val = line.Substring(c + 1).Trim();
                if (key.Equals("DisplayName", StringComparison.OrdinalIgnoreCase)) curDisplay = val;
                else if (key.Equals("PackageName", StringComparison.OrdinalIgnoreCase))
                {
                    pkgs.Add(new string[] { curDisplay ?? val, val });
                    curDisplay = null;
                }
            }

            int matched = 0, removed = 0, failed = 0;
            foreach (var kv in pkgs)
            {
                string display = kv[0] ?? "", pkg = kv[1] ?? "";
                bool hit = false;
                foreach (var pref in d.RemovePrefixes)
                {
                    if (string.IsNullOrWhiteSpace(pref)) continue;
                    if (display.StartsWith(pref, StringComparison.OrdinalIgnoreCase) ||
                        pkg.StartsWith(pref, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                }
                if (!hit) continue;

                matched++;
                Log("  Remove appx -> " + display);
                int rc = RunDism("/Image:\"" + mount + "\" /Remove-ProvisionedAppxPackage /PackageName:\"" + pkg + "\"", CancellationToken.None);
                if (rc == 0) removed++; else { failed++; Log("    (remove failed, exit " + rc + ")"); }
            }
            Log("Debloat: matched " + matched + ", removed " + removed + (failed > 0 ? ", failed " + failed : "")
                + (matched == 0 ? " (none of the selected apps were present in this image)" : ""));
        }

        private void ApplyMsix(string mount, InjectionOptions o)
        {
            var p = o != null ? o.Provision : null;
            if (p == null || p.MsixPackages == null || p.MsixPackages.Count == 0) return;
            MsixProvisioner.Apply(mount, p.MsixPackages, new LogSink(Log));
        }

        // Routes MsixProvisioner output through the engine's Log so MSIX lines land in
        // the operation log and the SSE stream exactly like every other servicing step.
        private sealed class LogSink : IProgress<string>
        {
            private readonly Action<string> _w;
            public LogSink(Action<string> w) { _w = w; }
            public void Report(string value) { if (_w != null) _w(value); }
        }

        // Runs dism.exe and returns its full stdout+stderr (for parsing list output).
        private string RunDismCapture(string args)
        {
            Log("dism.exe " + args);
            var psi = new ProcessStartInfo
            {
                FileName = "dism.exe",
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                string outp = p.StandardOutput.ReadToEnd();
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(120000);
                return outp + "\n" + err;
            }
        }

        private int RunDism(string args, CancellationToken ct)
        {
            Log("dism.exe " + args);
            return RunProcess("dism.exe", args, true, ct);
        }

        private int RunProcess(string exe, string args, bool parseProgress, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    if (parseProgress)
                    {
                        var m = PctRx.Match(e.Data);
                        double pct;
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out pct))
                        {
                            Prog((int)pct);
                            return;
                        }
                    }
                    string line = e.Data.Trim();
                    if (line.Length > 0 && !line.StartsWith("[")) Log(line);
                };
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log(e.Data.Trim()); };

                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                while (!p.WaitForExit(200))
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { p.Kill(); } catch { }
                        throw new OperationCanceledException(ct);
                    }
                }
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }
}
