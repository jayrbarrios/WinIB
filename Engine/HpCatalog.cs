using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Reads HP's official client driver-pack catalog and returns one
    /// <see cref="DriverPack"/> per product/OS.
    ///
    /// HP ships the catalog as a CAB (HPClientDriverPackCatalog.cab) containing
    /// HPClientDriverPackCatalog.xml. The XML has two cross-referenced sections:
    ///   NewDataSet > HPClientDriverPackCatalog
    ///     > ProductOSDriverPackList > ProductOSDriverPack
    ///         (SystemName, SystemId, OSName, Architecture, SoftPaqId)
    ///     > SoftPaqList > SoftPaq (Id, Name, Url)
    /// We build a SoftPaqId -> Url map from the SoftPaq list, then emit a row for
    /// each ProductOSDriverPack joined to its SoftPaq's download URL.
    ///
    /// The CAB is expanded with the in-box expand.exe. Element lookups use LocalName
    /// so a namespace (if any) won't break parsing. Like Lenovo, this fetches the
    /// pack only; the user extracts the SoftPaq .exe and points Local-drive at it.
    /// </summary>
    public static class HpCatalog
    {
        public const string DefaultCatalogUrl =
            "https://hpia.hpcloud.hp.com/downloads/driverpackcatalog/HPClientDriverPackCatalog.cab";

        // HP serves the same catalog from two hosts; try the primary, then fall back.
        private const string FallbackCatalogUrl =
            "https://ftp.hp.com/pub/caps-softpaq/cmit/HPClientDriverPackCatalog.cab";

        public static async Task<List<DriverPack>> FetchAsync(string url, string osFilter, CancellationToken ct)
        {
            var urls = new List<string>();
            if (!string.IsNullOrWhiteSpace(url)) urls.Add(url);
            if (!urls.Contains(FallbackCatalogUrl)) urls.Add(FallbackCatalogUrl);

            var problems = new List<string>();
            foreach (var u in urls)
            {
                ct.ThrowIfCancellationRequested();
                try { return await TryOneAsync(u, osFilter, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { problems.Add(Host(u) + " \u2192 " + ex.Message); }
            }
            throw new Exception("couldn't fetch HP catalog. " + string.Join("  ||  ", problems));
        }

        private static async Task<List<DriverPack>> TryOneAsync(string url, string osFilter, CancellationToken ct)
        {
            string baseName = "winidi_hp_" + Guid.NewGuid().ToString("N");
            string cabPath = Path.Combine(Path.GetTempPath(), baseName + ".cab"); // cab as a file in %TEMP%
            string outDir = Path.Combine(Path.GetTempPath(), baseName);           // separate extraction dir
            Directory.CreateDirectory(outDir);
            try
            {
                long size = 0;
                var head = new byte[4];
                using (var http = DellCatalog.CreateClient(TimeSpan.FromSeconds(180)))
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    var bytes = await resp.Content.ReadAsByteArrayAsync();
                    File.WriteAllBytes(cabPath, bytes);
                    size = bytes.Length;
                    Array.Copy(bytes, head, Math.Min(4, bytes.Length));
                }
                ct.ThrowIfCancellationRequested();

                // A real Microsoft cabinet starts with "MSCF". If not, we got an HTML/redirect page.
                bool isCab = size >= 4 && head[0] == 0x4D && head[1] == 0x53 && head[2] == 0x43 && head[3] == 0x46;
                if (!isCab)
                {
                    string peek = "";
                    try { peek = File.ReadAllText(cabPath); if (peek.Length > 160) peek = peek.Substring(0, 160); } catch { }
                    throw new Exception("not a cab (" + size + " bytes, starts '"
                        + System.Text.Encoding.ASCII.GetString(head) + "'). " + peek.Replace("\r", " ").Replace("\n", " "));
                }

                string expandOut = ExpandCab(cabPath, outDir);

                // expand mis-names its output (it uses the source cab's name), so don't trust the
                // extension: read whatever landed in outDir, skip a cab copy (MSCF), parse the rest.
                var produced = Directory.GetFiles(outDir);
                foreach (var f in produced)
                {
                    var h = new byte[4];
                    try { using (var fs = File.OpenRead(f)) fs.Read(h, 0, 4); } catch { continue; }
                    if (h[0] == 0x4D && h[1] == 0x53 && h[2] == 0x43 && h[3] == 0x46) continue; // skip cab copy
                    try { return ParseDoc(XDocument.Load(f), osFilter); }
                    catch { /* not valid XML — try the next file */ }
                }

                var names = produced.Select(Path.GetFileName).ToArray();
                throw new Exception("cab expanded but no XML found. expand: '" + expandOut
                    + "'; files: " + (names.Length == 0 ? "(nothing)" : string.Join(", ", names)));
            }
            finally
            {
                try { File.Delete(cabPath); } catch { }
                try { Directory.Delete(outDir, true); } catch { }
            }
        }

        private static string Host(string url)
        {
            try { return new Uri(url).Host; } catch { return url; }
        }

        private static string ExpandCab(string cab, string outDir)
        {
            // List the cab's members first (expand -D) and find the real .xml name,
            // then extract that exact member. Avoids the -F:* wildcard "copy whole file" quirk.
            string list = RunExpand("-D \"" + cab + "\"");
            var m = Regex.Match(list, @"[^\s\\/:*?""<>|]+\.xml", RegexOptions.IgnoreCase);

            string extract, mode;
            if (m.Success)
            {
                extract = RunExpand("\"" + cab + "\" -F:" + m.Value + " \"" + outDir + "\"");
                mode = "member=" + m.Value;
            }
            else
            {
                extract = RunExpand("\"" + cab + "\" -F:*.* \"" + outDir + "\"");
                mode = "no .xml in listing, tried -F:*.*";
            }
            return "[-D] " + Clip(list) + "  [" + mode + "] " + Clip(extract);
        }

        private static string RunExpand(string args)
        {
            var psi = new ProcessStartInfo("expand.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit(120000);
                return (o + " " + e).Replace("\r", " ").Replace("\n", " ").Trim();
            }
        }

        private static string Clip(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > 220 ? s.Substring(0, 220) : s;
        }

        /// <summary>Parse the catalog XML. <paramref name="osFilter"/> is "Win11" / "Win10" / null (all).</summary>
        public static List<DriverPack> Parse(string xml, string osFilter)
        {
            if (string.IsNullOrWhiteSpace(xml)) return new List<DriverPack>();
            return ParseDoc(XDocument.Parse(xml), osFilter);
        }

        public static List<DriverPack> ParseDoc(XDocument doc, string osFilter)
        {
            var packs = new List<DriverPack>();
            if (doc == null) return packs;

            // SoftPaqId -> download URL
            var urls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sp in doc.Descendants().Where(e => e.Name.LocalName == "SoftPaq"))
            {
                string id = Child(sp, "Id");
                string u = Child(sp, "Url");
                if (id.Length > 0 && u.Length > 0 && !urls.ContainsKey(id)) urls[id] = u;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pod in doc.Descendants().Where(e => e.Name.LocalName == "ProductOSDriverPack"))
            {
                string os = Child(pod, "OSName");
                string osNorm = os.IndexOf("11", StringComparison.Ordinal) >= 0 ? "Win11"
                              : os.IndexOf("10", StringComparison.Ordinal) >= 0 ? "Win10" : "";
                if (osNorm.Length == 0) continue;
                if (!string.IsNullOrEmpty(osFilter) &&
                    !string.Equals(osNorm, osFilter, StringComparison.OrdinalIgnoreCase)) continue;

                string arch = Child(pod, "Architecture");
                if (arch.Length > 0 && arch.IndexOf("64", StringComparison.Ordinal) < 0) continue; // 64-bit only

                string spid = Child(pod, "SoftPaqId");
                string url;
                if (spid.Length == 0 || !urls.TryGetValue(spid, out url)) continue;

                string name = Child(pod, "SystemName");
                if (name.Length == 0) name = Child(pod, "ProductName");
                if (name.Length == 0) name = Child(pod, "Name");
                if (name.Length == 0) name = spid;

                string sysId = Child(pod, "SystemId");
                string osVer = Child(pod, "OSVersion");

                string key = name + "|" + osNorm + "|" + osVer + "|" + spid;
                if (!seen.Add(key)) continue; // a SoftPaq covers many SystemIds; one row per product/OS

                string label = name
                    + (sysId.Length > 0 ? "  (" + sysId.Replace(",", "/") + ")" : "")
                    + "  \u2013  " + osNorm + (osVer.Length > 0 ? " " + osVer : "")
                    + "  [" + spid + "]";

                packs.Add(new DriverPack
                {
                    Vendor = "HP",
                    OS = osNorm,
                    Family = sysId,
                    Revision = spid,
                    FeatureUpdates = osVer,
                    Label = label,
                    FileName = FileNameFromUrl(url),
                    Url = url
                });
            }

            return packs.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string Child(XElement e, string localName)
        {
            var c = e.Elements().FirstOrDefault(x => x.Name.LocalName == localName);
            return c != null ? (c.Value ?? "").Trim() : "";
        }

        private static string FileNameFromUrl(string url)
        {
            try
            {
                string u = url.Split('?', '#')[0];
                int slash = u.LastIndexOf('/');
                string f = slash >= 0 ? u.Substring(slash + 1) : u;
                return f.Length > 0 ? f : "hp_driverpack.exe";
            }
            catch { return "hp_driverpack.exe"; }
        }
    }
}
