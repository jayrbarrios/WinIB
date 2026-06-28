using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Resolves and downloads the latest cumulative update for a given Windows version from the
    /// public Microsoft Update Catalog (catalog.update.microsoft.com). There is no official API,
    /// so this scrapes the catalog's search + download-dialog pages. It is best-effort: if the
    /// catalog page layout changes it may stop finding results, in which case the caller falls
    /// back to a user-supplied package folder.
    /// </summary>
    public class WindowsUpdateCatalog
    {
        private const string SearchUrl = "https://www.catalog.update.microsoft.com/Search.aspx?q=";
        private const string DialogUrl = "https://www.catalog.update.microsoft.com/DownloadDialog.aspx";

        private class Candidate
        {
            public string Guid;
            public string Title;
            public DateTime Date;
        }

        private class Row
        {
            public string Guid;
            public string Title;
            public int Index;
        }

        /// <summary>
        /// Finds the newest cumulative update matching product/displayVersion (x64) and downloads
        /// its package file(s) into destFolder. Returns the saved file paths (empty if none found).
        /// </summary>
        public List<string> DownloadLatestCumulative(string product, string displayVersion, string build,
            string destFolder, Action<string> log, Func<bool> cancelled)
        {
            var result = new List<string>();
            using (var http = MakeClient())
            {
                Candidate best = Search(http, BuildQuery(product, displayVersion), product, displayVersion, log, cancelled);
                if (best == null && !string.IsNullOrEmpty(displayVersion))
                {
                    // Broaden: drop the version filter (some months the LCU is labelled by the
                    // shared servicing branch rather than the enablement-package version).
                    log("  No exact match for " + displayVersion + "; widening the search ...");
                    best = Search(http, BuildQuery(product, null), product, null, log, cancelled);
                }
                if (best == null) { log("  No matching cumulative update found in the catalog."); return result; }

                log("  Selected: " + best.Title);
                List<string> urls = ResolveUrls(http, best.Guid);
                if (urls.Count == 0) { log("  Couldn't resolve a download link for that update."); return result; }

                foreach (var u in urls)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    string fn = SafeFileName(u);
                    string path = Path.Combine(destFolder, fn);
                    log("  Downloading " + fn + " ...");
                    Download(http, u, path);
                    result.Add(path);
                }
            }
            return result;
        }

        private static string BuildQuery(string product, string displayVersion)
        {
            string q = "Cumulative Update " + product;
            if (!string.IsNullOrEmpty(displayVersion)) q += " Version " + displayVersion;
            q += " x64";
            return q;
        }

        private Candidate Search(HttpClient http, string query, string product, string displayVersion,
                                 Action<string> log, Func<bool> cancelled)
        {
            if (cancelled != null && cancelled()) throw new OperationCanceledException();
            string html = http.GetStringAsync(SearchUrl + Uri.EscapeDataString(query)).GetAwaiter().GetResult();

            if (html.IndexOf("did not find any results", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (log != null) log("  Catalog reported no results for: " + query);
                return null;
            }

            var rows = ParseRows(html);
            if (log != null) log("  Catalog returned " + rows.Count + " row(s) for: " + query);
            if (rows.Count == 0 && log != null)
            {
                bool hasTable = html.IndexOf("updateMatches", StringComparison.OrdinalIgnoreCase) >= 0;
                log("  (Couldn't read the catalog results page - " + html.Length + " chars, results table " +
                    (hasTable ? "present" : "absent") + ".)");
            }

            Candidate best = null;
            int matched = 0;
            foreach (var r in rows)
            {
                if (!PassesFilter(r.Title, product, displayVersion)) continue;
                matched++;
                DateTime date = ExtractRowDate(html, r.Index);
                if (best == null || date > best.Date)
                    best = new Candidate { Guid = r.Guid, Title = r.Title, Date = date };
            }
            if (best == null && rows.Count > 0 && log != null)
                log("  " + rows.Count + " row(s) found, but none matched " + product +
                    (string.IsNullOrEmpty(displayVersion) ? "" : " " + displayVersion) + " x64 (non-preview).");
            return best;
        }

        // Parsing strategies, most tolerant first. The title link carries the update GUID in its
        // id ("{guid}_link") and/or its onclick ("goToDetails(...guid...)"); quoting varies, so we
        // match any anchor whose attributes contain a GUID and take its inner text as the title.
        private static List<Row> ParseRows(string html)
        {
            var list = new List<Row>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const string GUID = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

            var a = Regex.Matches(html, "<a\\b[^>]*?(" + GUID + ")[^>]*>(.*?)</a>",
                                  RegexOptions.Singleline | RegexOptions.IgnoreCase);
            foreach (Match m in a)
            {
                string guid = m.Groups[1].Value;
                string title = Clean(m.Groups[2].Value);
                if (title.Length == 0) continue;
                if (seen.Add(guid)) list.Add(new Row { Guid = guid, Title = title, Index = m.Index });
            }

            if (list.Count == 0)
            {
                var tr = Regex.Matches(html, "<tr[^>]*id=\"(" + GUID + ")\"[^>]*>(.*?)</tr>",
                                      RegexOptions.Singleline | RegexOptions.IgnoreCase);
                foreach (Match m in tr)
                {
                    string guid = m.Groups[1].Value;
                    Match t = Regex.Match(m.Groups[2].Value, "<a[^>]*>(.*?)</a>", RegexOptions.Singleline);
                    string title = t.Success ? Clean(t.Groups[1].Value) : "";
                    if (title.Length > 0 && seen.Add(guid)) list.Add(new Row { Guid = guid, Title = title, Index = m.Index });
                }
            }
            return list;
        }

        private static bool PassesFilter(string title, string product, string displayVersion)
        {
            if (title.IndexOf("Cumulative Update", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (title.IndexOf(".NET", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (title.IndexOf("Dynamic", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (title.IndexOf("Preview", StringComparison.OrdinalIgnoreCase) >= 0) return false;   // skip optional non-security previews
            if (title.IndexOf("x64", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (product != null && title.IndexOf(product, StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (!string.IsNullOrEmpty(displayVersion) && title.IndexOf(displayVersion, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private static string Clean(string s)
        {
            s = Regex.Replace(s, "<.*?>", " ");
            return Regex.Replace(s, "\\s+", " ").Trim();
        }

        // The "Last Updated" date sits a few cells after the title link, before the next row's link.
        private static DateTime ExtractRowDate(string html, int fromIndex)
        {
            int next = html.IndexOf("_link", fromIndex + 5, StringComparison.Ordinal);
            int end = next < 0 ? Math.Min(html.Length, fromIndex + 3000) : next;
            string seg = html.Substring(fromIndex, end - fromIndex);
            Match dm = Regex.Match(seg, "(\\d{1,2}/\\d{1,2}/\\d{4})");
            DateTime dt;
            if (dm.Success && DateTime.TryParse(dm.Groups[1].Value, CultureInfo.InvariantCulture,
                                                DateTimeStyles.None, out dt))
                return dt;
            return DateTime.MinValue;
        }

        private List<string> ResolveUrls(HttpClient http, string guid)
        {
            var urls = new List<string>();
            string json = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + guid + "\",\"updateID\":\"" + guid + "\"}]";
            string body = "updateIDs=" + Uri.EscapeDataString(json) +
                          "&updateIDsBlockedForImport=&wsusApiPresent=&contentImport=&sku=&serverName=&ssl=&portNumber=&version=";
            var content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
            var resp = http.PostAsync(DialogUrl, content).GetAwaiter().GetResult();
            string txt = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            var rx = new Regex("url\\s*=\\s*['\"]([^'\"]+\\.(?:msu|cab))['\"]", RegexOptions.IgnoreCase);
            foreach (Match m in rx.Matches(txt))
            {
                string u = m.Groups[1].Value;
                if (!urls.Contains(u)) urls.Add(u);
            }
            return urls;
        }

        private void Download(HttpClient http, string url, string path)
        {
            using (var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                resp.EnsureSuccessStatusCode();
                using (var s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    s.CopyTo(fs, 1 << 20);
                }
            }
        }

        private static string SafeFileName(string url)
        {
            try
            {
                string fn = Path.GetFileName(new Uri(url).LocalPath);
                if (!string.IsNullOrEmpty(fn)) return fn;
            }
            catch { }
            return "update-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".msu";
        }

        private static HttpClient MakeClient()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var c = new HttpClient(handler);
            c.Timeout = TimeSpan.FromMinutes(60);   // cumulative updates can be several hundred MB
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) WindowImageBuilder/1.1");
            c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            return c;
        }
    }
}
