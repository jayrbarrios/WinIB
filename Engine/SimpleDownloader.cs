using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Standalone resumable file downloader: HTTP Range resume + stall watchdog +
    /// wait-for-network retry. This mirrors the proven download logic in
    /// DriverInjector but has NO dependency on the image-build pipeline, so the
    /// "Download driver packs" utility can reuse it without touching the build path.
    /// Callbacks (progress 0-100 or -1 for marquee, and status text) fire on the
    /// awaiting thread; the UI side marshals them to the UI thread itself.
    /// </summary>
    public static class SimpleDownloader
    {
        public static async Task DownloadAsync(
            string url, string destPath,
            Action<int> progress, Action<string> status,
            CancellationToken ct)
        {
            const int stallMs = 30000;   // no bytes for 30s => treat the link as dropped
            const int maxAttempts = 50;
            long total = -1;

            void Prog(int p) { try { progress?.Invoke(p); } catch { } }
            void Stat(string s) { try { status?.Invoke(s); } catch { } }

            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string fileName = Path.GetFileName(destPath);

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                long existing = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;

                try
                {
                    using (var http = DellCatalog.CreateClient(Timeout.InfiniteTimeSpan))
                    {
                        var req = new HttpRequestMessage(HttpMethod.Get, url);
                        if (existing > 0)
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                        {
                            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                            {
                                Prog(100);
                                return; // disk copy already has all the bytes
                            }

                            bool resuming = resp.StatusCode == HttpStatusCode.PartialContent;
                            if (!resuming) existing = 0; // server ignored Range -> restart clean
                            if (resp.StatusCode != HttpStatusCode.OK && !resuming)
                                resp.EnsureSuccessStatusCode();

                            long contentLen = resp.Content.Headers.ContentLength ?? -1;
                            if (contentLen >= 0) total = existing + contentLen;

                            if (resuming && existing > 0)
                                Stat(string.Format(CultureInfo.InvariantCulture,
                                    "Resuming {0} from {1:n0} MB\u2026", fileName, existing / 1048576.0));

                            using (var src = await resp.Content.ReadAsStreamAsync())
                            using (var fs = new FileStream(destPath, resuming ? FileMode.Append : FileMode.Create,
                                       FileAccess.Write, FileShare.None, 1 << 20, true))
                            {
                                byte[] buf = new byte[1 << 20];
                                long sum = existing;
                                var sw = Stopwatch.StartNew();
                                long lastMs = 0;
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
                                    if (sw.ElapsedMilliseconds - lastMs >= 1000)
                                    {
                                        lastMs = sw.ElapsedMilliseconds;
                                        double secs = sw.Elapsed.TotalSeconds;
                                        double mbps = secs > 0 ? ((sum - existing) / 1048576.0) / secs : 0;
                                        if (total > 0)
                                            Stat(string.Format(CultureInfo.InvariantCulture,
                                                "{0} \u2013 {1:n0}/{2:n0} MB  ({3:n1} MB/s)",
                                                fileName, sum / 1048576.0, total / 1048576.0, mbps));
                                        else
                                            Stat(string.Format(CultureInfo.InvariantCulture,
                                                "{0} \u2013 {1:n0} MB  ({2:n1} MB/s)",
                                                fileName, sum / 1048576.0, mbps));
                                    }
                                }
                            }
                        }
                    }
                    Prog(100);
                    return; // completed
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Stat("Connection lost \u2013 waiting for the network\u2026 (" + ex.Message + ")");
                    Prog(-1);
                    await WaitForNetworkAsync(url, ct);
                    Stat("Network is back \u2013 resuming\u2026");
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
        private static async Task WaitForNetworkAsync(string url, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool nic = false;
                try { nic = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); } catch { }
                if (nic)
                {
                    try
                    {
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
    }
}
