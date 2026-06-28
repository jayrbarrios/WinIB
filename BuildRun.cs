using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator
{
    // Owns the build lifecycle so the Build page can start a run and the Log page can watch and
    // cancel it. Log lines flow through the shared BuildLog; phase/status/progress are raised as
    // events. Progress/status callbacks marshal to the UI thread via Progress&lt;T&gt;.
    public static class BuildRun
    {
        public enum Phase { Idle, Running, Succeeded, Failed, Cancelled }

        public static Phase Current { get; private set; } = Phase.Idle;
        public static bool IsRunning { get { return Current == Phase.Running; } }
        public static string StatusText { get; private set; } = "";

        public static event Action<Phase> PhaseChanged;
        public static event Action<string> StatusChanged;
        public static event Action<int> ProgressChanged;   // -1 = indeterminate, else 0..100

        private static CancellationTokenSource _cts;

        public static void Cancel()
        {
            var c = _cts;
            if (c != null) { try { c.Cancel(); } catch { } }
        }

        public static async void Start(InjectionOptions o, bool iso)
        {
            if (IsRunning) return;

            BuildLog.Clear();
            SetStatus("");
            SetPhase(Phase.Running);
            SetProgress(-1);
            BuildSession.NotifyBuilding(true);

            _cts = new CancellationTokenSource();
            var inj = new DriverInjector
            {
                CacheRoot = o.CacheRoot,
                ProgressPct = new Progress<int>(SetProgress),
                LogLine = new Progress<string>(l => BuildLog.Append(l)),
                StatusLine = new Progress<string>(SetStatus)
            };

            bool ok = false;
            try
            {
                BuildLog.Append("=== Starting integration ===");
                await inj.RunAsync(o, _cts.Token);
                SetProgress(100);
                BuildLog.Append("=== COMPLETE ===");
                LastBuild.Record(
                    iso ? Path.GetFileName(o.OutputIso) : "Offline image updated",
                    inj.DriversInjected,
                    o.Provision != null && o.Provision.Enabled,
                    o.Editions != null ? o.Editions.Count : 0);
                BuildHistory.Record(
                    iso ? Path.GetFileName(o.OutputIso) : "Offline image updated",
                    inj.DriversInjected,
                    o.Provision != null && o.Provision.Enabled,
                    o.Editions != null ? o.Editions.Count : 0,
                    true, BuildLog.Text);
                SetStatus(iso ? "Done. Built: " + o.OutputIso : "Done. Offline image updated.");
                BuildSession.BuiltSinceReset = true;
                ok = true;
                if (iso)
                {
                    try
                    {
                        if (File.Exists(o.OutputIso))
                            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + o.OutputIso + "\"") { UseShellExecute = true });
                    }
                    catch { }
                }
                SetPhase(Phase.Succeeded);
            }
            catch (OperationCanceledException)
            {
                BuildLog.Append("Cancelled by user. Cleaning up any mounts\u2026");
                SetStatus("Cancelling \u2013 cleaning up mounts\u2026");
                try { await inj.CleanupMountsAsync(); } catch { }
                SetStatus("Cancelled.");
                SetPhase(Phase.Cancelled);
            }
            catch (Exception ex)
            {
                BuildLog.Append("FAILED: " + ex.Message);
                SetStatus("Failed: " + ex.Message);
                try { await inj.CleanupMountsAsync(); } catch { }
                try
                {
                    BuildHistory.Record(
                        iso ? Path.GetFileName(o.OutputIso) : "Offline image",
                        inj.DriversInjected,
                        o.Provision != null && o.Provision.Enabled,
                        o.Editions != null ? o.Editions.Count : 0,
                        false, BuildLog.Text);
                }
                catch { }
                BuildSession.BuiltSinceReset = true;   // let "Start a new build" reset the selections
                SetPhase(Phase.Failed);
            }
            finally
            {
                SetProgress(ok ? 100 : 0);
                BuildSession.NotifyBuilding(false);   // unlock the nav rail
                var c = _cts; _cts = null; if (c != null) c.Dispose();
                AutoSaveLog(o);
            }
        }

        // Always write the session log to <working folder>\logs so every build keeps a record.
        private static void AutoSaveLog(InjectionOptions o)
        {
            try
            {
                string baseDir = (o != null && !string.IsNullOrWhiteSpace(o.CacheRoot))
                    ? o.CacheRoot
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                   "WinImageDriverIntegrator");
                string logs = Path.Combine(baseDir, "logs");
                Directory.CreateDirectory(logs);
                string path = Path.Combine(logs, "build-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                File.WriteAllText(path, BuildLog.Text);
                BuildLog.Append("Log saved: " + path);
            }
            catch { }
        }

        private static void SetPhase(Phase p)
        {
            Current = p;
            var h = PhaseChanged; if (h != null) h(p);
        }
        private static void SetStatus(string t)
        {
            StatusText = t ?? "";
            var h = StatusChanged; if (h != null) h(StatusText);
        }
        private static void SetProgress(int p)
        {
            var h = ProgressChanged; if (h != null) h(p);
        }
    }
}
