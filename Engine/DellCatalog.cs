using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>One Dell Family Driver Pack as parsed from the KB page.</summary>
    public sealed class DriverPack
    {
        public string Vendor { get; set; }     // "Dell" / "HP" / "Lenovo" - drives how the pack is extracted
        public string OS { get; set; }        // "Win11" / "Win10"
        public string Family { get; set; }     // filename slug, e.g. dellpromaxlaptopsm1mb16250
        public string Revision { get; set; }   // e.g. A08
        public string Label { get; set; }      // human-readable row text
        public string FileName { get; set; }   // win11_..._a08.zip
        public string Url { get; set; }
        public string FeatureUpdates { get; set; }   // e.g. "24H2, 25H2" (from the catalog columns)
        public string Source { get; set; }     // Dell only: "full catalog" / "family" (which source it came from)
        public List<string> SystemIds { get; set; }  // Dell full catalog: BIOS/System IDs this pack covers

        public override string ToString()
        {
            string s = string.Format("{0}  [{1} {2}]", Label, Family, Revision);
            if (!string.IsNullOrEmpty(FeatureUpdates)) s += "  \u2013  " + FeatureUpdates;
            if (!string.IsNullOrEmpty(Source)) s += "  \u00B7  " + Source;
            return s;
        }
    }

    public sealed class SystemIdentity
    {
        public string Manufacturer = "";
        public string Model = "";
        public string Sku = "";
        public bool IsWindows11 = true;
    }

    public static class DellCatalog
    {
        public const string DefaultCatalogUrl =
            "https://www.dell.com/support/kbdoc/en-us/000180534/dell-family-driver-packs";

        private static readonly Regex LinkRx = new Regex(
            "href\\s*=\\s*\"(?<url>https://fta\\.dell\\.com/0/DIA/Drivers/[^\"]+?\\.zip)\"",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex RevRx =
            new Regex("_(a\\d{2,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DateTokenRx =
            new Regex("A\\d{2,}\\s*\\(\\d{2}/\\d{2}/\\d{2}\\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex TagRx = new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex WsRx = new Regex("\\s+", RegexOptions.Compiled);
        private static readonly Regex NonAlnum = new Regex("[^a-z0-9]", RegexOptions.Compiled);
        private static readonly Regex CellSplitRx = new Regex("</t[dh]>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex FeatureRx = new Regex("windows\\s*1[01]\\s*\\(?\\s*(2[0-9]H[12])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Download and parse the Dell Family Driver Pack catalog.</summary>
        public static async Task<List<DriverPack>> FetchAsync(string url, CancellationToken ct = default(CancellationToken))
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

            string html = null;
            Exception last = null;
            for (int attempt = 1; attempt <= 3 && html == null; attempt++)
            {
                try
                {
                    using (var http = CreateClient(TimeSpan.FromSeconds(60)))
                    using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct))
                    {
                        resp.EnsureSuccessStatusCode();
                        html = await resp.Content.ReadAsStringAsync();
                    }
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException) throw;
                    last = ex;
                    if (attempt < 3) await Task.Delay(1500, ct);
                }
            }
            if (html == null)
                throw new Exception("Couldn't reach the Dell catalog after 3 attempts (check network/proxy). " +
                    (last != null ? last.Message : ""));

            var list = new List<DriverPack>();
            var rows = html.Split(new[] { "</tr>" }, StringSplitOptions.None);
            foreach (var row in rows)
            {
                var links = LinkRx.Matches(row);
                if (links.Count == 0) continue;

                string text = TagRx.Replace(row, " ");
                text = WebUtility.HtmlDecode(text);
                text = WsRx.Replace(text, " ").Trim();
                string label = DateTokenRx.Replace(text, "").Trim();
                if (label.Length > 70) label = label.Substring(0, 70).Trim();

                foreach (Match m in links)
                    list.Add(Parse(m.Groups["url"].Value, label));
            }

            // De-dup by URL first (same pack appears under several OS-version columns).
            var byUrl = list
                .GroupBy(p => p.Url, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First());

            // Then collapse to the newest revision per (OS, family slug), so the same
            // model doesn't appear once per Win11 feature-update column.
            var unique = byUrl
                .GroupBy(p => p.OS + "|" + p.Family, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => RevNum(x.Revision)).First())
                .OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (unique.Count == 0)
                throw new Exception("Parsed the page but found no driver pack links (Dell may have changed the layout).");

            // Best-effort: tag each pack with the Windows feature update(s) it's listed under
            // (24H2 / 25H2 / ...), read from the catalog's column headers. Never fatal.
            try
            {
                var fuMap = BuildFeatureUpdateMap(html);
                foreach (var p in unique)
                {
                    SortedSet<string> set;
                    if (!string.IsNullOrEmpty(p.Url) && fuMap.TryGetValue(p.Url, out set) && set.Count > 0)
                        p.FeatureUpdates = string.Join(", ", set);
                }
            }
            catch { }

            return unique;
        }

        // Map each pack URL to the feature-update column(s) it appears under (24H2/25H2/...).
        // The feature update lives in the table's column headers, not the zip filename.
        private static Dictionary<string, SortedSet<string>> BuildFeatureUpdateMap(string html)
        {
            var map = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
            string[] colFU = null;   // current table's column index -> feature update label
            foreach (var row in html.Split(new[] { "</tr>" }, StringSplitOptions.None))
            {
                var cells = CellSplitRx.Split(row);
                var rowFU = new string[cells.Length];
                bool anyFU = false;
                for (int i = 0; i < cells.Length; i++)
                {
                    string txt = WebUtility.HtmlDecode(TagRx.Replace(cells[i], " "));
                    var fm = FeatureRx.Match(txt);
                    if (fm.Success) { rowFU[i] = fm.Groups[1].Value.ToUpperInvariant(); anyFU = true; }
                }
                if (anyFU) { colFU = rowFU; continue; }   // header row -> remember column mapping
                if (colFU == null) continue;

                for (int i = 0; i < cells.Length && i < colFU.Length; i++)
                {
                    if (colFU[i] == null) continue;
                    var lm = LinkRx.Match(cells[i]);
                    if (!lm.Success) continue;
                    string url = lm.Groups["url"].Value;
                    SortedSet<string> set;
                    if (!map.TryGetValue(url, out set))
                    {
                        set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                        map[url] = set;
                    }
                    set.Add(colFU[i]);
                }
            }
            return map;
        }

        private static int RevNum(string rev)
        {
            if (string.IsNullOrEmpty(rev)) return -1;
            var m = Regex.Match(rev, "\\d+");
            return m.Success ? int.Parse(m.Value) : -1;
        }

        private static DriverPack Parse(string url, string label)
        {
            int slash = url.LastIndexOf('/');
            string file = slash >= 0 ? url.Substring(slash + 1) : url;
            string name = file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? file.Substring(0, file.Length - 4) : file;

            string os = name.StartsWith("win11", StringComparison.OrdinalIgnoreCase) ? "Win11"
                      : name.StartsWith("win10", StringComparison.OrdinalIgnoreCase) ? "Win10"
                      : "Unknown";

            string rev = "";
            var rm = RevRx.Match(name);
            if (rm.Success) rev = rm.Groups[1].Value.ToUpperInvariant();

            string slug = Regex.Replace(name, "^win1[01]_", "", RegexOptions.IgnoreCase);
            slug = RevRx.Replace(slug, "");

            return new DriverPack
            {
                Vendor = "Dell",
                OS = os,
                Family = slug,
                Revision = rev,
                Label = label,
                FileName = file,
                Url = url
            };
        }

        /// <summary>Proxy-aware HttpClient (uses the system proxy + default credentials).</summary>
        internal static HttpClient CreateClient(TimeSpan timeout)
        {
            HttpClientHandler handler;
            try
            {
                handler = new HttpClientHandler { UseProxy = true, UseDefaultCredentials = true };
                var proxy = WebRequest.GetSystemWebProxy();
                if (proxy != null)
                {
                    proxy.Credentials = CredentialCache.DefaultCredentials;
                    handler.Proxy = proxy;
                }
            }
            catch { handler = new HttpClientHandler(); }
            var c = new HttpClient(handler) { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (WinImageDriverIntegrator)");
            return c;
        }

        /// <summary>Query WMI for the local platform identity.</summary>
        public static SystemIdentity GetIdentity()
        {
            var id = new SystemIdentity();
            try
            {
                // SMBIOS data lives in the registry; reads the 64-bit view to avoid WOW redirection.
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    using (var bios = baseKey.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                    {
                        if (bios != null)
                        {
                            id.Manufacturer = (bios.GetValue("SystemManufacturer") as string) ?? "";
                            id.Model = (bios.GetValue("SystemProductName") as string) ?? "";
                            id.Sku = (bios.GetValue("SystemSKU") as string) ?? "";
                        }
                    }

                    using (var cv = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        if (cv != null)
                        {
                            string build = (cv.GetValue("CurrentBuildNumber") as string)
                                           ?? (cv.GetValue("CurrentBuild") as string) ?? "";
                            int b;
                            if (int.TryParse(build, out b))
                                id.IsWindows11 = b >= 22000;
                        }
                    }
                }
            }
            catch { }

            return id;
        }

        private static string Norm(string s)
        {
            return s == null ? "" : NonAlnum.Replace(s.ToLowerInvariant(), "");
        }

        /// <summary>Best-effort match of the local machine to a catalog entry.</summary>
        public static DriverPack AutoMatch(IEnumerable<DriverPack> pool, SystemIdentity id)
        {
            if (pool == null || id == null) return null;
            var packs = pool.ToList();
            if (packs.Count == 0) return null;

            var raw = new List<string>();
            if (!string.IsNullOrWhiteSpace(id.Model))
                raw.AddRange(id.Model.Split(new[] { ' ', '\t', '-', '/', ',' }, StringSplitOptions.RemoveEmptyEntries));
            if (!string.IsNullOrWhiteSpace(id.Sku)) raw.Add(id.Sku);

            // Only model-code tokens are distinctive (MB16250, MC14250, QVS1260, 5420 ...) - they contain
            // digits. Generic words ("Dell", "Pro", "Max", "Plus", "Latitude") are in every pack, so skip
            // them. Try the longest (most specific) code first.
            var codes = raw.Select(Norm)
                           .Where(t => t.Length >= 4 && t.Any(char.IsDigit))
                           .Distinct()
                           .OrderByDescending(t => t.Length)
                           .ToList();

            foreach (var nt in codes)
            {
                // Match across the family slug, the human label (full-catalog model names live here),
                // and the System IDs the pack covers.
                var hit = packs.FirstOrDefault(p =>
                    Norm(p.Family).Contains(nt) ||
                    Norm(p.Label).Contains(nt) ||
                    (p.SystemIds != null && p.SystemIds.Any(sid => Norm(sid) == nt)));
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>
        /// Load the comprehensive Dell coverage: the full Driver Pack Catalog (downloads.dell.com,
        /// covers Latitude/OptiPlex/Precision/Tablets incl. older models like the 5420) as the primary
        /// source, merged with the Family Driver Packs KB page (keeps the newest consolidated Dell Pro /
        /// Pro Max packs). Deduped by URL; each row is tagged with its source. If one source fails the
        /// other is still returned, so this never regresses below what either source alone provided.
        /// </summary>
        public static async Task<List<DriverPack>> FetchCombinedAsync(CancellationToken ct = default(CancellationToken))
        {
            List<DriverPack> full = null, family = null;
            string fullErr = null, famErr = null;

            try { full = await DellFullCatalog.FetchAsync(DellFullCatalog.DefaultCatalogUrl, null, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { fullErr = ex.Message; }

            try { family = await FetchAsync(DefaultCatalogUrl, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { famErr = ex.Message; }

            full = full ?? new List<DriverPack>();
            family = family ?? new List<DriverPack>();
            foreach (var p in full) if (string.IsNullOrEmpty(p.Source)) p.Source = "full catalog";
            foreach (var p in family) p.Source = "family";

            if (full.Count == 0 && family.Count == 0)
                throw new Exception("couldn't load either Dell source. Full catalog: " +
                    (fullErr ?? "0 packs") + "  ||  Family page: " + (famErr ?? "0 packs"));

            // Merge: full catalog first, then family entries whose download URL isn't already present.
            var merged = new List<DriverPack>(full);
            var seen = new HashSet<string>(full.Select(p => p.Url ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var p in family)
                if (!string.IsNullOrEmpty(p.Url) && seen.Add(p.Url)) merged.Add(p);

            return merged.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
